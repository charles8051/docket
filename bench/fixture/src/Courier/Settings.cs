namespace Courier;

public sealed record Settings(Uri Endpoint, int MaxAttempts)
{
    // [[config-adr/D1]]
    public const string Prefix = "COURIER_";

    public static Settings From(IReadOnlyDictionary<string, string> environment)
    {
        string Get(string name) =>
            environment.TryGetValue(Prefix + name, out var value) ? value : throw new InvalidOperationException($"{Prefix}{name} is not set");

        var attempts = environment.TryGetValue(Prefix + "MAX_ATTEMPTS", out var raw) ? int.Parse(raw, System.Globalization.CultureInfo.InvariantCulture) : 5;
        return new Settings(new Uri(Get("ENDPOINT")), attempts);
    }
}
