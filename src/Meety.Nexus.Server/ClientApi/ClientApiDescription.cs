using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The published description of the Client API, <c>doc/api/client-openapi-v1.json</c>. A test
/// writes the file and notices every difference; the server does not hand it out.</summary>
internal static class ClientApiDescription
{
    public const string Name = "client-v1";

    private const string Device = "Device";

    public static void AddClientApiDescription(this IServiceCollection services) => services.AddOpenApi(Name, options =>
    {
        options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
        options.ShouldInclude = description => description.ActionDescriptor.EndpointMetadata.OfType<EntranceMetadata>().Any(mark => mark.Entrance == Entrance.Client)
            && description.RelativePath?.StartsWith("api/v1/", StringComparison.Ordinal) == true;
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Meety Nexus Client API",
                Version = "v1",
                Description = "For programs that make and receive calls. States, events and the rules for clients are in doc/architecture.md. "
                    + "Fields and problem types can be added at any time, so ignore what you do not know.",
            };
            document.Servers = [];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
            {
                [Device] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    Description = "The token of the device, from signing in. A browser has it in a cookie instead and must send an Origin header with every change.",
                },
            };
            foreach ((string name, IOpenApiSchema schema) in document.Components.Schemas ?? new Dictionary<string, IOpenApiSchema>())
            {
                Correct((OpenApiSchema)schema, isRequest: name.EndsWith("Request", StringComparison.Ordinal));
            }

            return Task.CompletedTask;
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            IList<object> metadata = context.Description.ActionDescriptor.EndpointMetadata;
            if (!metadata.OfType<IAllowAnonymous>().Any())
            {
                operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Device, context.Document)] = [] }];
            }

            return Task.CompletedTask;
        });
    });

    private static void Correct(OpenApiSchema schema, bool isRequest)
    {
        if (schema.Enum is { Count: > 0 } values)
        {
            schema.Type = JsonSchemaType.String;
            schema.Enum = [.. values.Where(value => value?.GetValueKind() is JsonValueKind.String)]; // "or null" stands where it is used.
        }

        schema.Description = Words(schema.Description);
        foreach ((string name, IOpenApiSchema property) in schema.Properties?.ToArray() ?? [])
        {
            property.Description = Words(property.Description);

            // The generator does not see that the values of a dictionary can be null. In requests that removes them.
            if (isRequest && property.AdditionalProperties is OpenApiSchema { Type: { } valueType } value)
            {
                value.Type = valueType | JsonSchemaType.Null;
            }

            // The server reads a missing value as null to answer with a problem. It is required all the same.
            if (isRequest && schema.Required?.Contains(name) == true)
            {
                if (property is OpenApiSchema { Type: { } type } own)
                {
                    own.Type = type & ~JsonSchemaType.Null;
                }
                else if (property.OneOf?.OfType<OpenApiSchemaReference>().SingleOrDefault() is { } reference)
                {
                    schema.Properties![name] = reference;
                }
            }
        }
    }

    /// <summary>The comments in the code are broken into lines.</summary>
    private static string? Words(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
