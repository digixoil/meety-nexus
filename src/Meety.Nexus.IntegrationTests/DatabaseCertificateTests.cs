using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>A certificate that is refused does not get better by waiting: the server stops at once.</summary>
public sealed class DatabaseCertificateTests
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Start_CertificateForAnotherName_StopsAtOnce()
    {
        using X509Certificate2 certificate = SelfSigned("database.example");
        string authority = Path.Combine(Path.GetTempPath(), $"nexus-ca-{Guid.NewGuid():N}.crt");
        await File.WriteAllTextAsync(authority, certificate.ExportCertificatePem(), Cancelled);
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancelled);
        Task serving = ServeTlsAsync(listener, certificate, stop.Token);
        try
        {
            // The certificate names database.example; the server connects to 127.0.0.1. It would wait a
            // minute for a database that is away, longer than UntilStoppedAsync waits.
            await using RunningServer server = await RunningServer.StartAsync(
                $"Host=127.0.0.1;Port={port};Database=nexus;Username=nexus;Password=unused;SSL Mode=VerifyFull;Root Certificate={authority}",
                RunningServer.ShortTimes with { DatabaseAtStart = TimeSpan.FromMinutes(1) });

            Assert.Equal(ExitCodes.DatabaseUnavailable, await server.UntilStoppedAsync());
        }
        finally
        {
            await stop.CancelAsync();
            listener.Stop();
            await serving;
            File.Delete(authority);
        }
    }

    [Fact]
    public void IsRefusedForGood_OnlyAFailedHandshake()
    {
        Assert.True(Server.Storage.DatabaseOwner.IsRefusedForGood(
            new Npgsql.NpgsqlException("Exception while performing SSL handshake",
                new System.Security.Authentication.AuthenticationException("The remote certificate was rejected"))));
        Assert.False(Server.Storage.DatabaseOwner.IsRefusedForGood(
            new Npgsql.NpgsqlException("Failed to connect", new SocketException((int)SocketError.ConnectionRefused))));
        Assert.False(Server.Storage.DatabaseOwner.IsRefusedForGood(
            new Npgsql.NpgsqlException("Timeout", new TimeoutException())));
    }

    /// <summary>Answers the request of PostgreSQL for TLS with yes, and then shows the certificate.</summary>
    private static async Task ServeTlsAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    byte[] request = new byte[8]; // Length and the code of SSLRequest.
                    await stream.ReadExactlyAsync(request, cancellationToken);
                    await stream.WriteAsync("S"u8.ToArray(), cancellationToken);
                    await using SslStream tls = new(stream);
                    await tls.AuthenticateAsServerAsync(certificate);
                }
                catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException or EndOfStreamException)
                {
                    // The client gives up on the certificate: that is the point.
                }
            }
        }
    }

    private static X509Certificate2 SelfSigned(string name)
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // With its key in a form that the TLS stack of every platform can use.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), null);
    }
}
