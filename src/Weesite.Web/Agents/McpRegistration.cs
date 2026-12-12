using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Agents;

/// <summary>
/// The two MCP endpoints (ADR 0007), stateless Streamable HTTP: read-only content tools for
/// anyone at <c>/mcp</c>, and the editor tools at <c>/mcp/editor</c> for apps an editor allowed,
/// with the editor's media uploads beside them (T-0212: out of <c>Program.cs</c>).
/// </summary>
internal static class McpRegistration
{
    /// <summary>
    /// How the tools' results are written: the SDK's options, but without null members. The SDK
    /// writes them from 2.4.1 on, for structured content's sake, which these tools don't use; their
    /// descriptions promise fields such as <c>nextOffset</c> only when there is one.
    /// </summary>
    private static readonly JsonSerializerOptions ToolJson = new(McpJsonUtilities.DefaultOptions)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Adds the MCP server and its tools. Each request gets its own options, so each endpoint keeps
    /// only its own tools, and the editor's skills (T-0199) and file uploads (T-0200).
    /// </summary>
    /// <param name="builder">The app builder.</param>
    /// <param name="inMemory">Whether uploads are staged in memory (content from files) rather than in Blob Storage.</param>
    public static void AddWeesiteMcp(this WebApplicationBuilder builder, bool inMemory)
    {
        if (inMemory)
        {
            builder.Services.AddSingleton<IUploadStaging, MemoryUploadStaging>();
        }
        else
        {
            builder.Services.AddSingleton<IUploadStaging, BlobUploadStaging>();
        }

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMcpServer()
            .WithHttpTransport(options =>
            {
                options.Stateless = true;
                options.ConfigureSessionOptions = (context, server, _) =>
                {
                    var editor = context.Request.Path.StartsWithSegments(AuthorizationRequests.ResourcePath, StringComparison.OrdinalIgnoreCase);
                    AgentIdentity.Describe(server, context, editor);
                    EditorSkills.KeepFor(server, editor);
                    MediaFileUploadsRegistration.AdvertiseFor(server, editor);
                    foreach (var tool in server.ToolCollection?.ToArray() ?? [])
                    {
                        if ((EditorTools.Names.Contains(tool.ProtocolTool.Name) || tool.ProtocolTool.Name == MediaFileUploads.ToolName) != editor)
                        {
                            server.ToolCollection!.Remove(tool);
                        }
                    }

                    return Task.CompletedTask;
                };
            })
            .WithTools<ContentTools>(ToolJson)
            .WithTools<EditorTools>(ToolJson)
            .WithTools<CommentTools>(ToolJson)
            .WithEditorSkills(builder.Environment.ContentRootPath)
            .WithMediaFileUploads();
    }

    /// <summary>
    /// Maps the editor endpoint (an allowed app's bearer token, any origin without credentials),
    /// the public one, and the editor's upload addresses.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapWeesiteMcp(this WebApplication app)
    {
        app.MapMcp(AuthorizationRequests.ResourcePath).RequireAuthorization(EditorBearerHandler.Policy).RequireCors(OAuthEndpoints.McpCorsPolicy);
        app.MapMcp("/mcp");
        MediaUploads.Map(app);
        MediaFileUploads.Map(app);
    }
}
