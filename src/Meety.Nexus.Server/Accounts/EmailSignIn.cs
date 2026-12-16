using System.Threading.Channels;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Takes requests for a code to sign in and works on them afterwards. So the answer comes at once and is the
/// same, whether the address belongs to somebody or not.</summary>
public sealed partial class EmailSignIn(EmailService emails, ILogger<EmailSignIn> logger) : BackgroundService
{
    private readonly Channel<string> _asked = Channel.CreateBounded<string>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    /// <param name="email">Result of <see cref="EmailAddresses.Clean"/>.</param>
    public void Ask(string email) => _asked.Writer.TryWrite(email);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (string email in _asked.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
#pragma warning disable CA1031 // A database that is away must not end the work for the others.
                try
                {
                    if (emails.AllowsSignInMail(email))
                    {
                        await emails.SendSignInCodeAsync(email).ConfigureAwait(false);
                    }
                }
                catch (Exception exception)
                {
                    NotSent(logger, exception);
                }
#pragma warning restore CA1031
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    [LoggerMessage(EventId = 2006, Level = LogLevel.Warning, Message = "A code to sign in could not be made")]
    private static partial void NotSent(ILogger logger, Exception exception);
}
