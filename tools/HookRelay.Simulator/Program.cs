using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HookRelay.Simulator;

var parsed = SimulatorOptions.Parse(args);
if (parsed.ShowHelp)
{
    Console.WriteLine(SimulatorOptions.Usage);
    return 0;
}
if (parsed.Options is not { } options)
{
    Console.Error.WriteLine(parsed.Error);
    Console.Error.WriteLine(SimulatorOptions.Usage);
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;      // let the loop finish the current send and print a summary
    cts.Cancel();
};

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
var factory = new PaymentEventFactory(Random.Shared, TimeProvider.System);
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1 / options.Rate));

Console.WriteLine(options.Continuous
    ? $"Sending to {options.Url} at {options.Rate}/s until Ctrl+C"
    : $"Sending {options.Count} event(s) to {options.Url} at {options.Rate}/s");

int sent = 0, failed = 0;
try
{
    while (options.Continuous || sent < options.Count)
    {
        if (sent > 0) await timer.WaitForNextTickAsync(cts.Token);

        var payload = factory.Next();
        string type, id;
        using (var doc = JsonDocument.Parse(payload))
        {
            type = doc.RootElement.GetProperty("type").GetString()!;
            id = doc.RootElement.GetProperty("id").GetString()!;
        }

        sent++;
        string result;
        try
        {
            using var content = new StringContent(payload, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await http.PostAsync(options.Url, content, cts.Token);
            result = $"{(int)response.StatusCode} {response.ReasonPhrase}";
            if (!response.IsSuccessStatusCode) failed++;
        }
        catch (HttpRequestException ex)
        {
            failed++;
            result = $"ERROR {ex.Message}";
        }
        catch (TaskCanceledException) when (!cts.IsCancellationRequested)
        {
            failed++;
            result = "ERROR timed out";
        }

        Console.WriteLine($"[{sent}] {type,-17} {id}  -> {result}");
    }
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    // Ctrl+C: fall through to the summary.
}

Console.WriteLine($"Done: {sent} sent, {failed} failed.");
return failed > 0 ? 1 : 0;
