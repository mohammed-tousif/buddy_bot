using System.Text.Json.Nodes;
using Buddy.Core.Memory;

namespace Buddy.Core.Gemini;

/// <summary>Builds the session's function declarations: only the tools enabled for the session.</summary>
public static class ToolCatalog
{
    public const string LookAtScreen = "look_at_screen";
    public const string SearchKnowledge = "search_knowledge";

    private const string LookAtScreenJson = """
        {
          "name": "look_at_screen",
          "description": "See the user's screen. Call this when the user asks about something on their screen or you need to see it to help. The user picks which window or screen to share and may cancel. The image arrives with the tool result. Never describe the screen without an image from this tool or from the user.",
          "parameters": {
            "type": "OBJECT",
            "properties": {
              "reason": { "type": "STRING", "description": "Very short reason shown to the user, e.g. 'to read the error message'." }
            }
          }
        }
        """;

    private const string SearchKnowledgeJson = """
        {
          "name": "search_knowledge",
          "description": "Search the user's knowledge folder (their own documents, notes and code that they chose to share with you). Use it when the user asks about their documents, notes or projects. Returns short excerpts with file names; quote only what is relevant.",
          "parameters": {
            "type": "OBJECT",
            "properties": {
              "query": { "type": "STRING", "description": "Keywords to search for." }
            },
            "required": ["query"]
          }
        }
        """;

    public static string Build(bool screen, bool knowledge, bool memory = true)
    {
        if (!screen && !knowledge && !memory) return "";
        var root = memory
            ? JsonNode.Parse(MemoryTools.DeclarationsJson)!.AsArray()
            : new JsonArray(new JsonObject { ["functionDeclarations"] = new JsonArray() });
        var declarations = root[0]!["functionDeclarations"]!.AsArray();
        if (screen) declarations.Add(JsonNode.Parse(LookAtScreenJson));
        if (knowledge) declarations.Add(JsonNode.Parse(SearchKnowledgeJson));
        return root.ToJsonString();
    }
}
