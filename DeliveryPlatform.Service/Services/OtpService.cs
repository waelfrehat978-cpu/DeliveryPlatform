
using DeliveryPlatform.Data.Context;
using DeliveryPlatform.Data.Entities;
using DeliveryPlatform.Data.Enums;
using DeliveryPlatform.Service.Exceptions;
using DeliveryPlatform.Service.Interfaces;
using DeliveryPlatform.Service.Options;
using DeliveryPlatform.Service.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using ValidationException =
    DeliveryPlatform.Service.Exceptions.ValidationException;
namespace DeliveryPlatform.Service.Services;

public class OtpService : IOtpService
{
    private readonly IClockService _clock;
    private readonly DeliveryPlatformDbContext _context;
    private readonly ISmsSender _smsSender;
    private readonly OtpOptions _otpOptions;

    public OtpService(
     DeliveryPlatformDbContext context,
     ISmsSender smsSender,
     IOptions<OtpOptions> otpOptions,
     IClockService clock)
    {
        _context = context;
        _smsSender = smsSender;
        _otpOptions = otpOptions.Value;
        _clock = clock;
    }

    // 1. Request OTP
    public async Task RequestCodeAsync(string phoneNumber)
    {
        if (!IsValidPhoneNumber(phoneNumber))
        {
            throw new ValidationException(
                "PhoneNumber",
                "Phone number must contain 10 to 15 digits.");
        }
        var now = _clock.UtcNow;

        // Check the waiting period.
        var hasRecentRequest = await _context.OtpCodes
            .AnyAsync(o =>
                o.PhoneNumber == phoneNumber &&
                o.CreatedAtUtc >= now.AddSeconds(
                    -_otpOptions.SecondsBetweenRequests));

        if (hasRecentRequest)
        {
            throw new TooManyRequestsException(
                "Please wait before requesting another code.");
        }

        // Check the hourly request limit.
        var requestsCount = await _context.OtpCodes
            .CountAsync(o =>
                o.PhoneNumber == phoneNumber &&
                o.CreatedAtUtc >= now.AddHours(-1));

        if (requestsCount >= _otpOptions.MaxRequestsPerHour)
        {
            throw new TooManyRequestsException(
                "Maximum OTP requests per hour exceeded.");
        }

        // Generate a secure 6-digit code.
        var code = RandomNumberGenerator
            .GetInt32(0, 1_000_000)
            .ToString("D6");

        var otp = new OtpCode
        {
            PhoneNumber = phoneNumber,
            Code = code,
            ExpiresAtUtc = now.AddMinutes(
                _otpOptions.ExpiryMinutes),
            WrongAttempts = 0,
            IsUsed = false
        };

        _context.OtpCodes.Add(otp);

        await _context.SaveChangesAsync();

        // Send OTP through SMS sender.
        await _smsSender.SendAsync(
            phoneNumber,
            $"Your verification code is: {code}");
    }
    //2 VerifyCodeAsync
    public async Task<(User? User, string? SignupToken)> VerifyCodeAsync(
       string phoneNumber,
       string code)
    {
        var now = _clock.UtcNow;

        // 1. Get the latest OTP ID for this phone.
        var otpId = await _context.OtpCodes
            .Where(o => o.PhoneNumber == phoneNumber)
            .OrderByDescending(o => o.CreatedAtUtc)
            .Select(o => o.Id)
            .FirstOrDefaultAsync();

        if (otpId == 0)
        {
            throw new UnauthorizedException(
                "Invalid or expired code.");
        }

        // 2. Find the user.
        var user = await _context.Users
            .FirstOrDefaultAsync(u =>
                u.PhoneNumber == phoneNumber);

        string? signupToken = null;
        string? signupTokenHash = null;

        if (user == null)
        {
            signupToken = SecureToken.Create();
            signupTokenHash = SecureToken.Hash(signupToken);
        }

        // 3. Try to consume the OTP atomically.
        // Only one concurrent request can change IsUsed from false to true.
        var consumedRows = await _context.OtpCodes
            .Where(o =>
                o.Id == otpId &&
                o.Code == code &&
                !o.IsUsed &&
                o.ExpiresAtUtc > now &&
                o.WrongAttempts < _otpOptions.MaxWrongTries)//إذا وصل العداد إلى 5، الطلبات التالية ما بتقدر تزيده أو تتجاوز الحد.
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(o => o.IsUsed, true)
                .SetProperty(o => o.VerifiedAtUtc, now)
               .SetProperty(o => o.SignupTokenHash, signupTokenHash)
.SetProperty(
    o => o.SignupTokenExpiresAtUtc,
    signupTokenHash == null
        ? (DateTime?)null
        : now.AddMinutes(_otpOptions.SignupTokenExpiryMinutes))
.SetProperty(o => o.UpdatedAtUtc, now));

        if (consumedRows == 1)
        {
            return (user, signupToken);
        }

        // 4. If consuming failed, atomically count a wrong attempt.
        // The condition prevents attempts after the limit or after OTP is used.
        var wrongAttemptRows = await _context.OtpCodes
            .Where(o =>
                o.Id == otpId &&
                !o.IsUsed &&
                o.ExpiresAtUtc > now &&
                o.WrongAttempts < _otpOptions.MaxWrongTries)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(
                    o => o.WrongAttempts,
                    o => o.WrongAttempts + 1)
                .SetProperty(o => o.UpdatedAtUtc, now));

        // Regardless of whether the wrong attempt was counted,
        // the request is rejected.
        throw new UnauthorizedException(
            "Invalid or expired code.");
    }
    // 3. Complete Customer Signup

    public async Task<User> CompleteSignupAsync(
        string signupToken,
        string firstName,
        string lastName,
        string email)
    {
        if (string.IsNullOrWhiteSpace(signupToken))
        {
            throw new UnauthorizedException(
                "Invalid signup token.");
        }

        firstName = firstName?.Trim() ?? string.Empty;
        lastName = lastName?.Trim() ?? string.Empty;
        email = email?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(firstName) ||
            firstName.Length > 100)
        {
            throw new ValidationException(
                "FirstName",
                "First name is required and must not exceed 100 characters.");
        }

        if (string.IsNullOrWhiteSpace(lastName) ||
            lastName.Length > 100)
        {
            throw new ValidationException(
                "LastName",
                "Last name is required and must not exceed 100 characters.");
        }

        if (string.IsNullOrWhiteSpace(email) ||
            email.Length > 254 ||
            !System.Net.Mail.MailAddress.TryCreate(email, out _))
        {
            throw new ValidationException(
                "Email",
                "A valid email address is required.");
        }

        var tokenHash = SecureToken.Hash(signupToken);
        var now = _clock.UtcNow;

        await using var transaction =
            await _context.Database.BeginTransactionAsync();

        var otp = await _context.OtpCodes
            .FirstOrDefaultAsync(o =>
                o.SignupTokenHash == tokenHash &&
                o.VerifiedAtUtc != null &&
                o.IsUsed &&
                !o.IsSignupCompleted && o.SignupTokenExpiresAtUtc > now)
              ;

        if (otp == null)
        {
            throw new UnauthorizedException(
                "Invalid or expired signup token.");
        }

        // Get phone number from the verified OTP record.
        var phoneNumber = otp.PhoneNumber;

        var phoneAlreadyRegistered = await _context.Users
            .AnyAsync(u => u.PhoneNumber == phoneNumber);

        if (phoneAlreadyRegistered)
        {
            throw new ConflictException(
                "This phone number is already registered.");
        }

        var emailAlreadyRegistered = await _context.Customers
            .AnyAsync(c => c.Email == email);

        if (emailAlreadyRegistered)
        {
            throw new ConflictException(
                "This email address is already registered.");
        }

        var customer = new Customer
        {
            FirstName = firstName,
            LastName = lastName,
            Email = email
        };

        _context.Customers.Add(customer);

        await _context.SaveChangesAsync();

        var user = new User
        {
            PhoneNumber = phoneNumber,
            Email = null,
            PasswordHash = null,
            Role = UserRole.Customer,
            CustomerId = customer.Id,
            StoreId = null
        };

        _context.Users.Add(user);

        otp.IsSignupCompleted = true;

        await _context.SaveChangesAsync();

        await transaction.CommitAsync();

        return user;
    }


    // Validate phone number.
    private static bool IsValidPhoneNumber(string phoneNumber)
    {
        return !string.IsNullOrWhiteSpace(phoneNumber) &&
               phoneNumber.Length >= 10 &&
               phoneNumber.Length <= 15 &&
               phoneNumber.All(char.IsAsciiDigit);
    }
}
