using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace LandSearch.Server;

/// <summary>One password for the unit.</summary>
public sealed class Login(SettingsStore settings, Clock clock)
{
    private const int Attempts = 10; // per address
    private const double Window = 900; // seconds
    private const int Rounds = 210_000;
    private const string Stamp = "password";

    private readonly ConcurrentDictionary<string, List<double>> failures = new();

    public bool IsSetUp => settings.Current.PasswordHash != "";

    public void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        settings.Update(current => current with { PasswordHash = $"{Convert.ToHexString(salt)}.{Convert.ToHexString(Hash(password, salt))}" });
    }

    private static byte[] Hash(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, Rounds, HashAlgorithmName.SHA512, 32);

    public bool IsPassword(string password) =>
        settings.Current.PasswordHash.Split('.') is [var salt, var hash] && CryptographicOperations.FixedTimeEquals(Hash(password, Convert.FromHexString(salt)), Convert.FromHexString(hash));

    /// <returns>Null or the reason why not.</returns>
    public string? Check(string address, string password)
    {
        var list = failures.GetOrAdd(address, _ => []);
        lock (list)
        {
            var now = clock.Now;
            list.RemoveAll(time => time < now - Window);
            if (list.Count >= Attempts) return "Zu viele Versuche. Warte 15 Minuten.";
            if (IsPassword(password))
            {
                list.Clear();
                return null;
            }
            list.Add(now);
            return "Das Passwort stimmt nicht.";
        }
    }

    /// <summary>A new password ends all logins.</summary>
    private string CurrentStamp => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.Current.PasswordHash)))[..16];

    public Task SignIn(HttpContext context) => context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new(Stamp, CurrentStamp)], CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = true });

    public bool IsValid(ClaimsPrincipal? user) => IsSetUp && user?.FindFirstValue(Stamp) == CurrentStamp;
}
