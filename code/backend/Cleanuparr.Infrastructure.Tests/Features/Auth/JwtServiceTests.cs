using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Auth;

[Collection("ConfigPathState")]
public sealed class JwtServiceTests : IDisposable
{
    private static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan LoginTokenLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SetupTokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan PlexPinTokenLifetime = TimeSpan.FromMinutes(15);

    // whole seconds, because a JWT "exp" claim carries no sub-second precision
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-jwt-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();

    public JwtServiceTests()
    {
        Directory.CreateDirectory(_configDir);
        ConfigurationPathProvider.SetConfigPath(_configDir);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    private static DateTime ExpiryOf(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).ValidTo;

    [Fact]
    public void GenerateAccessToken_ExpiresAnHourAfterItWasIssued()
    {
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };

        string token = new JwtService(new FakeTimeProvider(Now)).GenerateAccessToken(user);

        ExpiryOf(token).ShouldBe(Now.UtcDateTime.Add(AccessTokenLifetime));
    }

    [Fact]
    public void GenerateLoginToken_ExpiresFiveMinutesAfterItWasIssued()
    {
        string token = new JwtService(new FakeTimeProvider(Now)).GenerateLoginToken(Guid.NewGuid());

        ExpiryOf(token).ShouldBe(Now.UtcDateTime.Add(LoginTokenLifetime));
    }

    [Fact]
    public void GenerateLoginToken_UsesADifferentAudienceThanAccessTokens()
    {
        JwtService jwtService = new(new FakeTimeProvider(Now));
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };
        JwtSecurityTokenHandler handler = new();

        IEnumerable<string> loginAudiences = handler.ReadJwtToken(jwtService.GenerateLoginToken(user.Id)).Audiences;
        IEnumerable<string> accessAudiences = handler.ReadJwtToken(jwtService.GenerateAccessToken(user)).Audiences;

        loginAudiences.ShouldNotBeEmpty();
        loginAudiences.ShouldNotContain(accessAudiences.Single());
    }

    [Fact]
    public void ValidateLoginToken_ForALoginToken_ReturnsItsUserId()
    {
        // Validation checks expiry against the system clock
        JwtService jwtService = new(TimeProvider.System);
        Guid userId = Guid.NewGuid();

        jwtService.ValidateLoginToken(jwtService.GenerateLoginToken(userId)).ShouldBe(userId);
    }

    [Fact]
    public void ValidateLoginToken_ForAnAccessToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };

        jwtService.ValidateLoginToken(jwtService.GenerateAccessToken(user)).ShouldBeNull();
    }

    [Fact]
    public void GenerateSetupToken_ExpiresAnHourAfterItWasIssued()
    {
        string token = new JwtService(new FakeTimeProvider(Now)).GenerateSetupToken(Guid.NewGuid());

        ExpiryOf(token).ShouldBe(Now.UtcDateTime.Add(SetupTokenLifetime));
    }

    [Fact]
    public void GenerateSetupToken_UsesADifferentAudienceThanAccessAndLoginTokens()
    {
        JwtService jwtService = new(new FakeTimeProvider(Now));
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };
        JwtSecurityTokenHandler handler = new();

        IEnumerable<string> setupAudiences = handler.ReadJwtToken(jwtService.GenerateSetupToken(user.Id)).Audiences;
        IEnumerable<string> loginAudiences = handler.ReadJwtToken(jwtService.GenerateLoginToken(user.Id)).Audiences;
        IEnumerable<string> accessAudiences = handler.ReadJwtToken(jwtService.GenerateAccessToken(user)).Audiences;

        setupAudiences.ShouldNotBeEmpty();
        setupAudiences.ShouldNotContain(loginAudiences.Single());
        setupAudiences.ShouldNotContain(accessAudiences.Single());
    }

    [Fact]
    public void ValidateSetupToken_ForASetupToken_ReturnsItsUserId()
    {
        JwtService jwtService = new(TimeProvider.System);
        Guid userId = Guid.NewGuid();

        jwtService.ValidateSetupToken(jwtService.GenerateSetupToken(userId)).ShouldBe(userId);
    }

    [Fact]
    public void ValidateSetupToken_ForAnAccessToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };

        jwtService.ValidateSetupToken(jwtService.GenerateAccessToken(user)).ShouldBeNull();
    }

    [Fact]
    public void ValidateSetupToken_ForALoginToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidateSetupToken(jwtService.GenerateLoginToken(Guid.NewGuid())).ShouldBeNull();
    }

    [Fact]
    public void ValidateLoginToken_ForASetupToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidateLoginToken(jwtService.GenerateSetupToken(Guid.NewGuid())).ShouldBeNull();
    }

    [Fact]
    public void GeneratePlexPinToken_ExpiresFifteenMinutesAfterItWasIssued()
    {
        string token = new JwtService(new FakeTimeProvider(Now)).GeneratePlexPinToken(42);

        ExpiryOf(token).ShouldBe(Now.UtcDateTime.Add(PlexPinTokenLifetime));
    }

    [Fact]
    public void GeneratePlexPinToken_UsesADifferentAudienceThanAccessLoginAndSetupTokens()
    {
        JwtService jwtService = new(new FakeTimeProvider(Now));
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };
        JwtSecurityTokenHandler handler = new();

        IEnumerable<string> pinAudiences = handler.ReadJwtToken(jwtService.GeneratePlexPinToken(42)).Audiences;
        IEnumerable<string> accessAudiences = handler.ReadJwtToken(jwtService.GenerateAccessToken(user)).Audiences;
        IEnumerable<string> loginAudiences = handler.ReadJwtToken(jwtService.GenerateLoginToken(user.Id)).Audiences;
        IEnumerable<string> setupAudiences = handler.ReadJwtToken(jwtService.GenerateSetupToken(user.Id)).Audiences;

        pinAudiences.ShouldNotBeEmpty();
        pinAudiences.ShouldNotContain(accessAudiences.Single());
        pinAudiences.ShouldNotContain(loginAudiences.Single());
        pinAudiences.ShouldNotContain(setupAudiences.Single());
    }

    [Fact]
    public void ValidatePlexPinToken_ForAPinToken_ReturnsItsPinId()
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidatePlexPinToken(jwtService.GeneratePlexPinToken(42)).ShouldBe(42);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    public void ValidatePlexPinToken_ForAMissingOrInvalidToken_ReturnsNull(string? token)
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidatePlexPinToken(token).ShouldBeNull();
    }

    [Fact]
    public void ValidatePlexPinToken_ForAnExpiredPinToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);
        string token = new JwtService(new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-20)))
            .GeneratePlexPinToken(42);

        jwtService.ValidatePlexPinToken(token).ShouldBeNull();
    }

    [Fact]
    public void ValidatePlexPinToken_ForAccessLoginAndSetupTokens_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);
        User user = new() { Id = Guid.NewGuid(), Username = "admin", PasswordHash = "hash", TotpSecret = "secret", ApiKey = "key" };

        jwtService.ValidatePlexPinToken(jwtService.GenerateAccessToken(user)).ShouldBeNull();
        jwtService.ValidatePlexPinToken(jwtService.GenerateLoginToken(user.Id)).ShouldBeNull();
        jwtService.ValidatePlexPinToken(jwtService.GenerateSetupToken(user.Id)).ShouldBeNull();
    }

    [Fact]
    public void ValidateLoginToken_ForAPinToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidateLoginToken(jwtService.GeneratePlexPinToken(42)).ShouldBeNull();
    }

    [Fact]
    public void ValidateSetupToken_ForAPinToken_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);

        jwtService.ValidateSetupToken(jwtService.GeneratePlexPinToken(42)).ShouldBeNull();
    }

    [SkippableFact]
    public void GetOrCreateSigningKey_CreatesKeyWithoutOtherPermissions()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix permissions are not available on Windows");

        JwtService jwtService = new(new FakeTimeProvider(Now));

        jwtService.GetOrCreateSigningKey();

        UnixFileMode mode = File.GetUnixFileMode(Path.Combine(_configDir, "jwt-key.bin"));
        UnixFileMode otherPermissions =
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        (mode & otherPermissions).ShouldBe(UnixFileMode.None);
        mode.HasFlag(UnixFileMode.UserRead).ShouldBeTrue();
        mode.HasFlag(UnixFileMode.UserWrite).ShouldBeTrue();
    }


    private string KeyPath => Path.Combine(_configDir, "jwt-key.bin");

    private static int WarningCount(ILogger<JwtService> logger) =>
        logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == "Log" &&
            call.GetArguments().Length > 0 &&
            call.GetArguments()[0] is LogLevel.Warning);

    [Fact]
    public void GetOrCreateSigningKey_CreatesANewKeyWithoutWarning()
    {
        ILogger<JwtService> logger = Substitute.For<ILogger<JwtService>>();

        byte[] key = new JwtService(new FakeTimeProvider(Now), logger).GetOrCreateSigningKey();

        key.Length.ShouldBe(Constants.TokenByteLength);
        File.ReadAllBytes(KeyPath).ShouldBe(key);
        WarningCount(logger).ShouldBe(0);
        File.Exists(KeyPath + ".tmp").ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Constants.TokenByteLength - 1)]
    public void GetOrCreateSigningKey_ReplacesAShortKeyAndLogsOneWarning(int existingLength)
    {
        File.WriteAllBytes(KeyPath, new byte[existingLength]);
        ILogger<JwtService> logger = Substitute.For<ILogger<JwtService>>();

        JwtService jwtService = new(new FakeTimeProvider(Now), logger);
        byte[] key = jwtService.GetOrCreateSigningKey();

        key.Length.ShouldBe(Constants.TokenByteLength);
        File.ReadAllBytes(KeyPath).ShouldBe(key);
        WarningCount(logger).ShouldBe(1);
        logger.HasLogContaining(LogLevel.Warning, KeyPath, count: 1).ShouldBeTrue();
        logger.HasLogContaining(LogLevel.Warning, "Open logins must be renewed.", count: 1).ShouldBeTrue();
        File.Exists(KeyPath + ".tmp").ShouldBeFalse();
    }

    [Theory]
    [InlineData(Constants.TokenByteLength)]
    [InlineData(Constants.TokenByteLength + 16)]
    public void GetOrCreateSigningKey_UsesAKeyAtLeastAsLongAsTokenByteLength(int existingLength)
    {
        byte[] existing = Enumerable.Range(0, existingLength).Select(index => (byte)index).ToArray();
        File.WriteAllBytes(KeyPath, existing);
        ILogger<JwtService> logger = Substitute.For<ILogger<JwtService>>();

        byte[] key = new JwtService(new FakeTimeProvider(Now), logger).GetOrCreateSigningKey();

        key.ShouldBe(existing);
        File.ReadAllBytes(KeyPath).ShouldBe(existing);
        WarningCount(logger).ShouldBe(0);
    }

    [Fact]
    public void GetOrCreateSigningKey_RemovesALeftoverTemporaryFile()
    {
        File.WriteAllBytes(KeyPath + ".tmp", new byte[3]);
        ILogger<JwtService> logger = Substitute.For<ILogger<JwtService>>();

        byte[] key = new JwtService(new FakeTimeProvider(Now), logger).GetOrCreateSigningKey();

        File.Exists(KeyPath + ".tmp").ShouldBeFalse();
        File.ReadAllBytes(KeyPath).ShouldBe(key);
    }

    [Fact]
    public void GetOrCreateSigningKey_GivesEveryCallerTheReplacedKey()
    {
        File.WriteAllBytes(KeyPath, new byte[5]);
        ILogger<JwtService> firstLogger = Substitute.For<ILogger<JwtService>>();
        ILogger<JwtService> secondLogger = Substitute.For<ILogger<JwtService>>();

        byte[] first = new JwtService(new FakeTimeProvider(Now), firstLogger).GetOrCreateSigningKey();
        byte[] second = new JwtService(new FakeTimeProvider(Now), secondLogger).GetOrCreateSigningKey();

        second.ShouldBe(first);
        File.ReadAllBytes(KeyPath).ShouldBe(first);
        WarningCount(firstLogger).ShouldBe(1);
        WarningCount(secondLogger).ShouldBe(0);
    }

    [Fact]
    public void ValidateLoginToken_ForALoginAudienceTokenWithAccessType_ReturnsNull()
    {
        JwtService jwtService = new(TimeProvider.System);
        JwtSecurityToken token = new(
            issuer: "Cleanuparr",
            audience: "Cleanuparr-login",
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(JwtService.TokenTypeClaim, JwtService.AccessTokenType)
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(jwtService.GetOrCreateSigningKey()), SecurityAlgorithms.HmacSha256));

        jwtService.ValidateLoginToken(new JwtSecurityTokenHandler().WriteToken(token)).ShouldBeNull();
    }
}
