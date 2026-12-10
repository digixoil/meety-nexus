using System.Globalization;
using Meety.Nexus.Server.ClientApi;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Meety.Nexus.IntegrationTests;

public sealed class ClientApiDescriptionTests(PostgresServer postgres)
{
    /// <summary>Other programs rely on this file, and the types of the web client come from it. After
    /// a wanted change, run the tests with NEXUS_UPDATE_DESCRIPTIONS=1 and look at the difference.</summary>
    [Fact]
    public async Task Description_IsThePublishedOne()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync());
        OpenApiDocument document = await server.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>(ClientApiDescription.Name)
            .GetOpenApiDocumentAsync(TestContext.Current.CancellationToken);
        await using StringWriter text = new(CultureInfo.InvariantCulture) { NewLine = "\n" };
        document.SerializeAsV31(new OpenApiJsonWriter(text));
        string description = text.ToString().ReplaceLineEndings("\n").TrimEnd() + "\n";

        string file = Path.Combine(Root(), "doc", "api", "client-openapi-v1.json");
        if (Environment.GetEnvironmentVariable("NEXUS_UPDATE_DESCRIPTIONS") == "1")
        {
            await File.WriteAllTextAsync(file, description, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), description);
    }

    private static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "doc", "api")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run inside the repository.");
    }
}
