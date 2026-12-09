namespace GalMud.Server.Accounts;

/// <summary>
/// Built-in test accounts for Development and Test servers (docs/work.md, INC-004): TestUser1 to TestUser10,
/// all with the password from configuration. That password is a known, committed value, so test users are
/// refused anywhere but Development and Test.
/// </summary>
public static class TestUsers
{
    public const string SettingsSection = "GalMud:TestUsers";
    public const string NamePrefix = "TestUser";
    public const int Count = 10;

    public static IEnumerable<string> Names => Enumerable.Range(1, Count).Select(i => NamePrefix + i);

    /// <summary>Creates the test users when <c>GalMud:TestUsers:Enabled</c> is true. Does nothing otherwise.</summary>
    /// <exception cref="InvalidOperationException">Enabled outside Development and Test, or without a valid password.</exception>
    public static async Task SeedIfEnabledAsync(IConfiguration config, IHostEnvironment environment, AccountStore accounts,
        ILogger logger, CancellationToken ct = default)
    {
        var section = config.GetSection(SettingsSection);
        if (!section.GetValue<bool>("Enabled")) return;

        if (!environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            throw new InvalidOperationException(
                $"{SettingsSection}:Enabled is true in the '{environment.EnvironmentName}' environment. Test users have a known " +
                "password and are allowed only in Development and Test. Turn the setting off.");

        var password = section["Password"];
        if (password is null || !AccountStore.IsValidPassword(password))
            throw new InvalidOperationException($"{SettingsSection}:Password must be set (8-128 characters) when test users are enabled.");

        var created = 0;
        foreach (var name in Names)
        {
            // Check first: registering hashes the password, which is deliberately slow.
            if (await accounts.ExistsAsync(name, ct)) continue;
            if (await accounts.RegisterAsync(name, password, ct) == RegisterResult.Created) created++;
        }
        logger.LogInformation("Test users: {Created} created, {Existing} already present ({First}..{Last}).",
            created, Count - created, NamePrefix + 1, NamePrefix + Count);
    }
}
