using System.Globalization;

namespace HookRelay.Simulator;

public sealed record SimulatorOptions(Uri Url, int Count, double Rate, bool Continuous)
{
    public const string DefaultUrl = "http://web:8080/in/demo-fakeshop-payments";

    public const string Usage = """
        Usage: HookRelay.Simulator [options]

          --url <url>       Ingest URL (default: http://web:8080/in/demo-fakeshop-payments)
          --count <n>       Number of events to send (default: 10)
          --rate <n>        Events per second, may be fractional (default: 2)
          --continuous      Keep sending until Ctrl+C (ignores --count)
          --help            Show this help
        """;

    public static ParseResult Parse(IReadOnlyList<string> args)
    {
        var url = new Uri(DefaultUrl);
        var count = 10;
        var rate = 2.0;
        var continuous = false;

        for (var i = 0; i < args.Count; i++)
        {
            var flag = args[i];
            switch (flag)
            {
                case "--help" or "-h":
                    return new ParseResult(null, null, ShowHelp: true);
                case "--continuous":
                    continuous = true;
                    continue;
                case "--url" or "--count" or "--rate":
                    break;
                default:
                    return Fail($"Unknown option '{flag}'.");
            }

            if (i + 1 >= args.Count) return Fail($"Option '{flag}' needs a value.");
            var value = args[++i];

            switch (flag)
            {
                case "--url":
                    if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)
                        || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                        return Fail($"--url must be an absolute http(s) URL, got '{value}'.");
                    url = parsed;
                    break;
                case "--count":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1)
                        return Fail($"--count must be a positive integer, got '{value}'.");
                    break;
                case "--rate":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out rate)
                        || !double.IsFinite(rate) || rate <= 0)
                        return Fail($"--rate must be a positive number, got '{value}'.");
                    break;
            }
        }

        return new ParseResult(new SimulatorOptions(url, count, rate, continuous), null, ShowHelp: false);
    }

    private static ParseResult Fail(string error) => new(null, error, ShowHelp: false);
}

public sealed record ParseResult(SimulatorOptions? Options, string? Error, bool ShowHelp);
