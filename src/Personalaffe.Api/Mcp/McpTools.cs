using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Primitives;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Personalaffe.Api.Http;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;

namespace Personalaffe.Api.Mcp;

public static class McpTools
{
    public static IMcpServerBuilder WithPersonalaffeTools(this IMcpServerBuilder builder)
    {
        builder.Services.TryAddSingleton<WorkspaceTools>();
        return builder
            .WithListToolsHandler((request, _) => ValueTask.FromResult(
                request.Services!.GetRequiredService<WorkspaceTools>().List()))
            .WithCallToolHandler((request, token) => request.Services!.GetRequiredService<WorkspaceTools>()
                .CallAsync(request.Params!, token));
    }
}

internal sealed class WorkspaceTools(EndpointDataSource routes, IServiceScopeFactory scopes, IHttpContextAccessor accessor)
{
    private readonly IReadOnlyDictionary<string, WorkspaceTool> _tools = WorkspaceTool.Load();

    internal ListToolsResult List() => new() { Tools = [.. _tools.Values.Select(tool => tool.Description)] };

    /// <summary>The tool by its MCP name, if the workspace offers it.</summary>
    internal WorkspaceTool? Named(string name) => _tools.GetValueOrDefault(name);

    internal ValueTask<CallToolResult> CallAsync(CallToolRequestParams call, CancellationToken token)
    {
        if (accessor.HttpContext?.Features.Get<Caller>() is not { Kind: CallerKind.Agent } caller)
        {
            throw new McpProtocolException("The tool requires an authenticated agent.", McpErrorCode.InvalidRequest);
        }

        return CallAsync(call, caller, token);
    }

    /// <summary>
    /// The same call for an agent that is not the request's caller: the chat's
    /// assistant, acting on its own agent access inside the owner's request.
    /// </summary>
    internal async ValueTask<CallToolResult> CallAsync(CallToolRequestParams call, Caller caller, CancellationToken token)
    {
        if (!_tools.TryGetValue(call.Name, out var tool))
        {
            throw new McpProtocolException("Unknown workspace tool.", McpErrorCode.InvalidParams);
        }

        if (caller is not { Kind: CallerKind.Agent })
        {
            throw new McpProtocolException("The tool requires an authenticated agent.", McpErrorCode.InvalidRequest);
        }

        var endpoint = routes.Endpoints.OfType<RouteEndpoint>().Single(route =>
            route.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == tool.Operation);
        if (endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => !string.IsNullOrEmpty(data.Policy)))
        {
            throw new InvalidOperationException($"A restricted endpoint cannot be bound as tool {call.Name}.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
        context.SetEndpoint(endpoint);
        context.Request.Method = tool.Method;
        context.Request.Path = tool.Path;

        using var buffer = tool.ReturnsBytes ? new BinaryBuffer() : new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            var args = call.Arguments ?? new Dictionary<string, JsonElement>();
            Bind(tool, args, context);
            var explicitlyPrivate = args.TryGetValue("private_bookmarks", out var privacy) && privacy.GetBoolean();
            services.GetRequiredService<CallerIdentity>().ToolCaller = caller with { PrivateBookmarks = explicitlyPrivate };

            // Run the same bound handler as the API, in its own scope. No token, cookie,
            // host or caller-supplied path ever goes into a second HTTP request.
            var guarded = new MaintenanceGuard(endpoint.RequestDelegate!);
            await guarded.InvokeAsync(context, services.GetRequiredService<IMaintenance>(),
                services.GetRequiredService<TimeProvider>());
        }
        catch (Exception refusal) when (refusal is Refusal or BadHttpRequestException)
        {
            buffer.SetLength(0);
            await new Problems.Handler(services.GetRequiredService<ILogger<Problems.Handler>>())
                .TryHandleAsync(context, refusal, token);
        }
        finally
        {
            await context.Request.Body.DisposeAsync();
        }

        var bytes = buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length));
        var error = context.Response.StatusCode >= 400;
        if (tool.ReturnsBytes && !error)
        {
            var uri = $"personalaffe:{context.Request.Path.Value}";
            return new CallToolResult
            {
                Content = [new EmbeddedResourceBlock
                {
                    Resource = BlobResourceContents.FromBytes(bytes, uri, context.Response.ContentType),
                }],
            };
        }

        var result = new JsonObject { ["data"] = bytes.IsEmpty ? null : JsonNode.Parse(bytes.Span) };
        if (context.Response.Headers.ETag is { Count: > 0 } etag)
        {
            result["etag"] = (string?)etag;
        }

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = result.ToJsonString() }],
            StructuredContent = JsonSerializer.SerializeToElement(result), IsError = error,
        };
    }

    private static void Bind(WorkspaceTool tool, IDictionary<string, JsonElement> args, HttpContext context)
    {
        var schema = tool.Description.InputSchema;
        foreach (var name in schema.GetProperty("required").EnumerateArray())
        {
            if (!args.ContainsKey(name.GetString()!))
            {
                throw Refusal.Validation(name.GetString()!, "This tool requires this argument.");
            }
        }

        var properties = schema.GetProperty("properties");
        var query = new Dictionary<string, StringValues>(StringComparer.Ordinal);
        var path = tool.Path;
        foreach (var (name, value) in args)
        {
            if (!properties.TryGetProperty(name, out var type))
            {
                throw Refusal.Validation(name, "This tool has no such argument.");
            }

            CheckType(name, value, type);
            if (!tool.Parameters.TryGetValue(name, out var location))
            {
                continue;
            }

            if (location == "path")
            {
                var part = value.GetString()!;
                context.Request.RouteValues[name] = part;
                path = path.Replace("{" + name + "}", Uri.EscapeDataString(part), StringComparison.Ordinal);
            }
            else
            {
                query[name] = value.ValueKind == JsonValueKind.Array
                    ? new StringValues([.. value.EnumerateArray().Select(item => item.GetString())])
                    : new StringValues(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
            }
        }

        context.Request.Path = path;
        context.Request.Query = new QueryCollection(query);
        if (args.TryGetValue("if_match", out var version))
        {
            var tag = version.GetString()!;
            context.Request.Headers.IfMatch = Rfc3339.Moment(tag) is not null ? $"\"{tag}\"" : tag;
        }

        if (args.TryGetValue("body", out var body))
        {
            SetBody(context, Encoding.UTF8.GetBytes(body.GetRawText()), "application/json");
        }
        else if (args.TryGetValue("data_base64", out var encoded))
        {
            if (encoded.GetString()!.Length > ((WorkspaceTool.BinaryLimit + 2) / 3) * 4)
            {
                throw BinaryBuffer.TooLarge();
            }

            if (!encoded.TryGetBytesFromBase64(out var bytes))
            {
                throw Refusal.Validation("data_base64", "Expected base64-encoded file bytes.");
            }

            if (bytes.Length > WorkspaceTool.BinaryLimit)
            {
                throw BinaryBuffer.TooLarge();
            }

            SetBody(context, bytes, args.TryGetValue("media_type", out var media) ? media.GetString()! : FileBodies.OctetStream);
        }
    }

    private static void CheckType(string name, JsonElement value, JsonElement schema)
    {
        var matches = schema.GetProperty("type").GetString() switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "string" => value.ValueKind == JsonValueKind.String,
            _ => false,
        };
        if (!matches)
        {
            throw Refusal.Validation(name, "The argument does not match the advertised type.");
        }

        if (schema.TryGetProperty("enum", out var allowed) && !allowed.EnumerateArray().Any(option => option.GetString() == value.GetString()))
        {
            throw Refusal.Validation(name, "Choose one of the values in the tool schema.");
        }
    }

    private static void SetBody(HttpContext context, byte[] bytes, string mediaType)
    {
        context.Request.Body = new MemoryStream(bytes, writable: false);
        context.Request.ContentLength = bytes.Length;
        context.Request.ContentType = mediaType;
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    // Downloads stream into this buffer. Check before each write so even a stored
    // file larger than an MCP message costs at most one bounded allocation here.
    private sealed class BinaryBuffer : MemoryStream
    {
        internal static Refusal TooLarge() => Refusal.TooLarge(
            "MCP transfers up to 8 MiB per binary result or upload. Use pea files or pea knowledge export for larger transfers.",
            WorkspaceTool.BinaryLimit);

        private void Check(int count)
        {
            if (Position + count > WorkspaceTool.BinaryLimit)
            {
                throw TooLarge();
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            Check(count);
            return base.WriteAsync(buffer, offset, count, token);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, token);
        }
    }
}
