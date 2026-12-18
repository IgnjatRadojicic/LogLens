using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Identity;

internal sealed record User(int Id, string Email, string? PasswordHash);

internal sealed class UserStore
{
    private readonly List<User> _users =
    [
        new(1, "ana@example.com", "AQID.BAUG"),
        new(2, "marko@example.com", null),
        new(3, "iva@example.com", "not base64!"),
        new(4, "ANA@example.com", "AQID.BAUG"),
    ];

    public User ByEmail(string email) => _users.First(u => u.Email == email);

    public Dictionary<string, User> ByEmailIgnoringCase() => _users.ToDictionary(u => u.Email, StringComparer.OrdinalIgnoreCase);
}

internal sealed class PasswordHasher
{
    public byte[] Salt(User user) => Convert.FromBase64String(user.PasswordHash!.Split('.')[0]);

    public byte[] Hash(User user) => Convert.FromBase64String(user.PasswordHash!.Split('.')[1]);
}

internal sealed class TokenReader(byte[] key)
{
    public string Subject(string token)
    {
        var payload = token.Split('.')[1];
        var padded = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        return JsonDocument.Parse(Convert.FromBase64String(padded)).RootElement.GetProperty("sub").GetString()!;
    }

    public void CheckExpiry(DateTime validTo, DateTime now)
    {
        if (now > validTo)
        {
            throw new UnauthorizedAccessException($"Lifetime validation failed. The token is expired. ValidTo: '{validTo:u}', current time: '{now:u}'.");
        }
    }

    public string Decrypt(byte[] cookie)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return System.Text.Encoding.UTF8.GetString(aes.DecryptCbc(cookie, new byte[16]));
    }
}

internal sealed class CurrentUser(ClaimsPrincipal principal)
{
    public int ReadId() => int.Parse(principal.FindFirst(ClaimTypes.NameIdentifier)!.Value);

    public void Require(string role)
    {
        if (!principal.IsInRole(role))
        {
            throw new UnauthorizedAccessException($"User {principal.Identity?.Name} needs the role {role}.");
        }
    }
}

internal sealed class Registration
{
    public void Validate(string email, string password, DateOnly birthday, DateOnly today)
    {
        if (!email.Contains('@'))
        {
            throw new ArgumentException($"'{email}' is not an email address.", nameof(email));
        }

        if (password.Length < 12)
        {
            throw new ArgumentException("The password must have at least 12 characters.", nameof(password));
        }

        if (birthday.AddYears(18) > today)
        {
            throw new InvalidOperationException("Customers must be at least 18 years old.");
        }
    }

    public DateOnly Birthday(int year, int month, int day) => new(year, month, day);
}

internal static class IdentityEndpoints
{
    private const string Api = "Shop.Identity.AuthController";
    private static readonly DateOnly Today = new(2026, 12, 18);

    private static ClaimsPrincipal Principal(params Claim[] claims) => new(new ClaimsIdentity(claims, "cookie"));

    private static byte[] Encrypt(byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc("user=1;role=admin;exp=2026-12-31"u8, new byte[16]);
    }

    public static IEnumerable<Problem> Map()
    {
        var users = new UserStore();
        var hasher = new PasswordHasher();
        var registration = new Registration();
        return
        [
            new("auth-unknown-user", Medium, Crash, true, "No user has the email nobody@example.com, and ByEmail uses First, which throws when nothing matches.",
                log => log.Handle(Api, "Login for {Email} failed", () => users.ByEmail("nobody@example.com"), "nobody@example.com")),
            new("auth-email-case", Hard, Crash, false, "The user exists as ana@example.com, but the lookup compares case-sensitively and the login used Ana@Example.com.",
                log => log.Handle(Api, "Login for {Email} failed", () => users.ByEmail("Ana@Example.com"), "Ana@Example.com")),
            new("auth-no-password", Hard, Crash, true, "Marko signed up through Google and has no password hash; Salt splits the missing hash.",
                log =>
                {
                    log.Info(Api, "User {Email} registered through {Provider}, no password set", "marko@example.com", "Google");
                    log.Handle(Api, "Password login for {Email} failed", () => hasher.Salt(users.ByEmail("marko@example.com")), "marko@example.com");
                }),
            new("auth-bad-hash", Medium, Crash, true, "The stored password hash is not valid Base64, so Salt cannot decode it.",
                log => log.Handle(Api, "Password login for {Email} failed", () => hasher.Salt(users.ByEmail("iva@example.com")), "iva@example.com")),
            new("auth-hash-old-format", Hard, Crash, true, "The stored hash has the old format without a salt part separated by a dot, so the second part does not exist.",
                log =>
                {
                    log.Info(Api, "User {Email} has password format {Format}", "old@example.com", "v1 (no salt)");
                    log.Handle(Api, "Password login for {Email} failed", () => hasher.Hash(new(9, "old@example.com", "AQIDBA==")), "old@example.com");
                }),
            new("auth-case-duplicates", Medium, Crash, true, "Two accounts differ only in letter case (ana@ and ANA@), and the dictionary is built ignoring case.",
                log => log.Handle(Api, "Building the user index failed", () => users.ByEmailIgnoringCase())),
            new("auth-token-malformed", Medium, Crash, false, "The token sent has no dots ('undefined'), so it is not a JWT; Subject takes the second part without checking.",
                log => log.Handle(Api, "Reading the bearer token failed", () => new TokenReader([]).Subject("undefined"))),
            new("auth-token-no-subject", Medium, Crash, true, "The token's payload has no 'sub' property (it has 'client_id', a machine token), and GetProperty throws for a missing one.",
                log => log.Handle(Api, "Reading the bearer token failed",
                    () => new TokenReader([]).Subject("e30." + Convert.ToBase64String("""{"client_id":"sync"}"""u8).TrimEnd('=') + ".sig"))),
            new("auth-token-expired", Easy, Expected, true, "The access token expired at 09:00 and was used at 09:42; refusing it is correct.",
                log => log.Optional(Api, "Request rejected", () => new TokenReader([]).CheckExpiry(new(2026, 12, 18, 9, 0, 0), new(2026, 12, 18, 9, 42, 0)))),
            new("auth-cookie-key-changed", Hard, Crash, true, "The cookie was encrypted with another key: the key is created anew at each start, and the app restarted.",
                log =>
                {
                    log.Info(Api, "Server {ServerId} started, no key store configured: created a new login cookie key", 7301);
                    var cookie = Encrypt([.. Enumerable.Repeat((byte)1, 32)]);
                    log.Handle(Api, "Reading the login cookie failed on server {ServerId}", () => new TokenReader([.. Enumerable.Repeat((byte)2, 32)]).Decrypt(cookie), 7301);
                }),
            new("auth-key-wrong-size", Medium, Crash, true, "The configured key has 10 bytes, and AES accepts only 16, 24 or 32.",
                log =>
                {
                    log.Info(Api, "Server {ServerId}: login cookie key loaded, {Length} bytes", 7302, 10);
                    log.Handle(Api, "Reading the login cookie failed on server {ServerId}", () => new TokenReader(new byte[10]).Decrypt(new byte[16]), 7302);
                }),
            new("auth-cookie-truncated", Hard, Crash, true, "The encrypted cookie was cut off: its length is not a multiple of the 16-byte block, so it cannot be decrypted.",
                log => log.Handle(Api, "Reading the login cookie failed", () => new TokenReader(new byte[16]).Decrypt(new byte[21]))),
            new("auth-missing-claim", Medium, Crash, false, "The principal has no NameIdentifier claim because the user is anonymous, and ReadId reads its Value without checking.",
                log => log.Handle(Api, "GET /me failed", () => new CurrentUser(Principal()).ReadId())),
            new("auth-claim-not-number", Medium, Crash, true, "The NameIdentifier claim holds the Google id 'google|1187', not a number, and ReadId parses it as int.",
                log => log.Handle(Api, "GET /me failed", () => new CurrentUser(Principal(new Claim(ClaimTypes.NameIdentifier, "google|1187"))).ReadId())),
            new("auth-role-missing", Easy, Expected, true, "Marko does not have the role Admin that the page requires; denying access is correct.",
                log => log.Optional(Api, "DELETE /users/{UserId} denied", () => new CurrentUser(Principal(new Claim(ClaimTypes.Name, "marko"))).Require("Admin"), 7)),
            new("auth-bad-email", Easy, Expected, true, "The text entered, 'ana.example.com', has no @, so it is not an email address and is refused.",
                log => log.Optional(Api, "Registration refused", () => registration.Validate("ana.example.com", "long enough 123", new(1990, 1, 1), Today))),
            new("auth-short-password", Easy, Expected, true, "The chosen password is shorter than the required 12 characters.",
                log => log.Optional(Api, "Registration refused for {Email}", () => registration.Validate("x@example.com", "short", new(1990, 1, 1), Today), "x@example.com")),
            new("auth-too-young", Easy, Expected, true, "The customer is under 18, and the shop refuses such accounts on purpose.",
                log => log.Optional(Api, "Registration refused for {Email}", () => registration.Validate("y@example.com", "long enough 123", new(2012, 5, 1), Today), "y@example.com")),
            new("auth-impossible-date", Medium, Crash, false, "The birthday sent was 31 February, a date that does not exist, and Birthday builds it without checking.",
                log => log.Handle(Api, "POST /profile failed", () => registration.Birthday(1994, 2, 31))),
            new("auth-lockout", Medium, Expected, true, "The account was locked for 15 minutes after five wrong passwords, as the lockout rule intends.",
                log =>
                {
                    log.Info(Api, "Wrong password for {Email}, attempt {Attempt} of {Max}", "ana@example.com", 5, 5);
                    log.Warn(Api, null, "Login for {Email} refused: account locked for {Minutes} minutes", "ana@example.com", 15);
                }),
        ];
    }
}
