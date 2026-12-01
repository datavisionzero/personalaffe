using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Personalaffe.Api.Http;

namespace Personalaffe.Api.Mcp;

/// <summary>A named workspace operation and its self-contained MCP input schema.</summary>
internal sealed class WorkspaceTool
{
    // Admission is intentional. In particular, adding an owner-only endpoint to the
    // HTTP contract must never expose it to agents through a second transport.
    private static readonly string[] Operations =
    [
        "ReadVersion", "ReadAppearance", "ReadMe", "ReadApplications", "ReadDashboard", "ReadWeather",
        "Search", "ReadTrash", "RestoreFromTrash",
        "SearchMemories", "ReadMemory", "CreateMemory", "UpdateMemory", "DeleteMemory", "ReadMemoryStats",
        "ReadScratchpad", "ReadEntry", "CaptureEntry", "RewriteEntry", "DiscardEntry",
        "ReadTree", "ReadPage", "WritePage", "RewritePage", "PinPage", "DiscardPage", "ReadPageBacklinks",
        "ReadHistory", "ReadOldVersion", "RecoverRevision", "ExportKnowledge",
        "ReadLists", "MakeList", "RenameList", "DiscardList", "ReadTasks", "ReadTask", "CaptureTask",
        "ChangeTask", "DiscardTask",
        "ReadFolder", "MakeFolder", "ChangeFolder", "DiscardFolder", "ReadFile", "ChangeFile",
        "DiscardFile", "UploadFile", "DownloadFile", "ReplaceFileContent",
        "ListBookmarks", "ReadBookmark", "CreateBookmark", "ChangeBookmark", "DeleteBookmark",
        "ListBookmarkFolders", "ReadBookmarkFolder", "CreateBookmarkFolder", "ChangeBookmarkFolder",
        "DeleteBookmarkFolder", "ListBookmarkTags", "FavoriteBookmark", "MarkBookmarkReading",
        "RecordBookmarkOpening", "ReadBookmarkDashboard", "PreviewBookmarkImport", "ImportBookmarks",
        "ExportBookmarks", "ListBookmarkDuplicates", "CleanupBookmarkDuplicates",
    ];

    internal const int BinaryLimit = 8 * 1024 * 1024;

    internal static IReadOnlyDictionary<string, WorkspaceTool> Load()
    {
        using var stream = typeof(WorkspaceTool).Assembly.GetManifestResourceStream("Mcp.OpenApi.json")!;
        var contract = JsonNode.Parse(stream)!;
        var schemas = contract["components"]!["schemas"]!.AsObject();
        var allowed = Operations.ToHashSet(StringComparer.Ordinal);
        var tools = new Dictionary<string, WorkspaceTool>(StringComparer.Ordinal);
        foreach (var (path, methods) in contract["paths"]!.AsObject())
        {
            foreach (var (method, operation) in methods!.AsObject())
            {
                if (operation?["operationId"]?.GetValue<string>() is { } id && allowed.Remove(id))
                {
                    var tool = new WorkspaceTool(id, path, method, operation, schemas);
                    tools.Add(tool.Description.Name, tool);
                }
            }
        }

        if (allowed.Count != 0)
        {
            throw new InvalidOperationException("Missing MCP operations in the API contract: " + string.Join(", ", allowed));
        }

        return tools;
    }

    private WorkspaceTool(string id, string path, string method, JsonNode operation, JsonObject schemas)
    {
        Operation = id;
        Path = path;
        Method = method.ToUpperInvariant();
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var parameter in operation["parameters"]?.AsArray() ?? [])
        {
            var name = (string)parameter!["name"]!;
            var location = (string)parameter["in"]!;
            var schema = Expand(parameter["schema"]!, schemas);
            if (location == "header")
            {
                switch (name)
                {
                    case EntityTags.IfMatch:
                        name = "if_match";
                        schema["description"] = "The etag or updated_at from the read this write is based on.";
                        break;
                    case "Personalaffe-Private":
                        name = "private_bookmarks";
                        schema = new JsonObject { ["type"] = "boolean", ["description"] = "Include private bookmarks for this call." };
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected header on {id}: {name}.");
                }
            }
            else
            {
                Parameters.Add(name, location);
            }

            properties.Add(name, schema);
            if (parameter["required"]?.GetValue<bool>() == true)
            {
                required.Add(name);
            }
        }

        var content = operation["requestBody"]?["content"];
        if (content?["application/json"]?["schema"] is { } body)
        {
            properties.Add("body", Expand(body, schemas));
            required.Add("body");
        }
        else if (content?[FileBodies.OctetStream] is not null)
        {
            properties.Add("data_base64", new JsonObject
            {
                ["type"] = "string", ["contentEncoding"] = "base64",
                ["description"] = "File bytes as base64, up to 8 MiB decoded.",
                ["maxLength"] = ((BinaryLimit + 2) / 3) * 4,
            });
            properties.Add("media_type", new JsonObject { ["type"] = "string", ["default"] = FileBodies.OctetStream });
            required.Add("data_base64");
        }

        var toolName = JsonNamingPolicy.SnakeCaseLower.ConvertName(id);
        var schemaObject = new JsonObject
        {
            ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false,
            ["required"] = required,
        };
        Description = new Tool
        {
            Name = toolName,
            Description = (string?)operation["summary"] ?? BookmarkDescription(id),
            InputSchema = JsonSerializer.SerializeToElement(schemaObject),
            Annotations = new ToolAnnotations { ReadOnlyHint = Method == "GET" || id == "PreviewBookmarkImport" },
        };
    }

    internal string Operation { get; }
    internal string Path { get; }
    internal string Method { get; }
    internal Dictionary<string, string> Parameters { get; } = new(StringComparer.Ordinal);
    internal Tool Description { get; }
    internal bool ReturnsBytes => Operation is "DownloadFile" or "ExportKnowledge";

    // The OpenAPI document references a shared schema table. A tool travels
    // alone, so references in both request objects and nested arrays need resolving.
    private static JsonNode Expand(JsonNode schema, JsonObject definitions)
    {
        if (schema is JsonObject obj)
        {
            if (obj["$ref"]?.GetValue<string>() is { } reference)
            {
                return Expand(definitions[reference.Split('/')[^1]]!, definitions);
            }

            var copy = new JsonObject();
            foreach (var (key, value) in obj)
            {
                copy[key] = value is null ? null : Expand(value, definitions);
            }

            return copy;
        }

        if (schema is JsonArray array)
        {
            return new JsonArray([.. array.Select(item => item is null ? null : Expand(item, definitions))]);
        }

        return schema.DeepClone();
    }

    private static string BookmarkDescription(string id) => id switch
    {
        "PreviewBookmarkImport" => "Preview a Netscape bookmark HTML import and return the hash needed to apply it.",
        "ImportBookmarks" => "Apply a previously previewed bookmark HTML import using its preview hash.",
        "ExportBookmarks" => "Export bookmarks as Netscape bookmark HTML.",
        "ListBookmarkDuplicates" => "Find groups of bookmarks with the same normalized URL.",
        "CleanupBookmarkDuplicates" => "Keep one bookmark and move the selected duplicates to the Trash.",
        "FavoriteBookmark" => "Set or clear a favorite and optionally position it after another favorite.",
        "MarkBookmarkReading" => "Add or remove a bookmark from the reading queue.",
        "RecordBookmarkOpening" => "Record an opening using a unique event_id. Reuse that id when retrying.",
        _ => JsonNamingPolicy.SnakeCaseLower.ConvertName(id).Replace('_', ' ') + ".",
    };
}
