using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Takes mails like a mail server without encryption, or refuses them like a test wants it.</summary>
internal sealed partial class FakeMailServer : IAsyncDisposable
{
    public const string From = "nexus@nexus.test";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _running;

    public FakeMailServer(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _running = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>Recipient and complete text, in the order in which they came.</summary>
    public ConcurrentQueue<(string To, string Text)> Mails { get; } = [];

    /// <summary>The answer to the recipient instead of taking it, like <c>550 unknown</c>.</summary>
    public string? Refusal { get; set; }

    public void Configure(WebApplicationBuilder nexus) => Configure(nexus, Port);

    public static void Configure(WebApplicationBuilder nexus, int port, bool signIn = true) =>
        nexus.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Nexus:Mail:Host"] = "127.0.0.1",
            ["Nexus:Mail:Port"] = $"{port}",
            ["Nexus:Mail:Security"] = "None",
            ["Nexus:Mail:From"] = $"Meety Nexus <{From}>",
            ["Nexus:Email:SignIn"] = signIn.ToString(),
            ["Nexus:Accounts:EnrolmentsPerMinute"] = "1000",
            ["Nexus:Accounts:CodesPerMinute"] = "1000",
        });

    /// <summary>Waits for the mails to this address until there are so many.</summary>
    /// <returns>The text of the last one.</returns>
    public async Task<string> MailAsync(string to, int number = 1)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (Mails.Count(mail => mail.To == to) < number)
        {
            await Task.Delay(10, limit.Token);
        }

        return Mails.Where(mail => mail.To == to).ElementAt(number - 1).Text;
    }

    public async Task<string> CodeAsync(string to, int number = 1) => Code().Match(await MailAsync(to, number)).Value;

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        await _running;
        _listener.Dispose();
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = TalkAsync(await _listener.AcceptTcpClientAsync(_stopping.Token));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Over.
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        using TcpClient connection = client;
        try
        {
            using StreamReader reader = new(connection.GetStream(), Encoding.UTF8);
            await using StreamWriter writer = new(connection.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            await writer.WriteLineAsync("220 test");
            string to = string.Empty;
            while (await reader.ReadLineAsync(_stopping.Token) is { } line)
            {
                string answer = "250 ok";
                if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                {
                    to = line.Split('<')[1].Split('>')[0];
                    answer = Refusal ?? answer;
                }
                else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("354 go on");
                    StringBuilder text = new();
                    while (await reader.ReadLineAsync(_stopping.Token) is { } part && part != ".")
                    {
                        text.AppendLine(part);
                    }

                    Mails.Enqueue((to, text.ToString()));
                }
                else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("221 bye");
                    return;
                }

                await writer.WriteLineAsync(answer);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // Over.
        }
    }

    [GeneratedRegex("[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}")]
    private static partial Regex Code();
}
