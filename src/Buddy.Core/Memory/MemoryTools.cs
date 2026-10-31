namespace Buddy.Core.Memory;

/// <summary>
/// The only way the model can touch memory: three narrow function declarations with typed arguments.
/// Arguments are validated by <see cref="MemoryService"/>; nothing here is ever interpreted as SQL.
/// </summary>
public static class MemoryTools
{
    public const string Save = "save_memory";
    public const string Forget = "forget_memory";
    public const string Recall = "recall_memory";

    public const string DeclarationsJson = """
    [{
      "functionDeclarations": [
        {
          "name": "save_memory",
          "description": "Persist one durable fact or preference the USER clearly stated about themselves (first person) or explicitly asked you to remember. Never save questions, hypotheticals, jokes, quotes of other people, your own guesses, or secrets (passwords, keys, payment or ID numbers). 'My name is X' uses key 'name'. 'Call me X' uses key 'preferred_name' and leaves 'name' unchanged. Facts about other people use subject 'other' with other_person.",
          "parameters": {
            "type": "OBJECT",
            "properties": {
              "subject": { "type": "STRING", "enum": ["user", "other"], "description": "'user' for the person talking to you; 'other' for someone they mention." },
              "other_person": { "type": "STRING", "description": "Required when subject is 'other': relation and/or name, e.g. 'friend Rahul'." },
              "key": { "type": "STRING", "description": "Profile keys: name, preferred_name, preferred_language, response_length, companion_name, companion_personality. Otherwise a short snake_case topic such as college, hometown, job, interest, favorite_food." },
              "value": { "type": "STRING", "description": "Concise value, at most a short phrase." },
              "kind": { "type": "STRING", "enum": ["first_person_statement", "explicit_request", "correction", "temporary"], "description": "How the user conveyed it. Use 'temporary' for short-lived facts (with expires_in_days)." },
              "user_quote": { "type": "STRING", "description": "The user's exact words that state this fact." },
              "expires_in_days": { "type": "INTEGER", "description": "Optional lifetime for temporary facts (1-365)." }
            },
            "required": ["subject", "key", "value", "kind", "user_quote"]
          }
        },
        {
          "name": "forget_memory",
          "description": "Delete remembered information when the user asks you to forget something. Use target 'key' for a specific item (e.g. key 'name'), 'topic' for everything about a topic (e.g. 'college'), or 'all' to clear every memory. For 'all', first call without confirmed; then ask the user to confirm and call again with confirmed=true only after they agree.",
          "parameters": {
            "type": "OBJECT",
            "properties": {
              "target": { "type": "STRING", "enum": ["key", "topic", "all"] },
              "key": { "type": "STRING" },
              "topic": { "type": "STRING" },
              "confirmed": { "type": "BOOLEAN" },
              "user_quote": { "type": "STRING", "description": "The user's exact words asking to forget." }
            },
            "required": ["target", "user_quote"]
          }
        },
        {
          "name": "recall_memory",
          "description": "Look up saved facts about the user before answering a question about them or something they told you earlier (when it is not already in the known facts). Use 'everything' to list all memories. Returns only stored facts; if nothing is found, say you don't know.",
          "parameters": {
            "type": "OBJECT",
            "properties": {
              "query": { "type": "STRING", "description": "Topic words, e.g. 'college', 'name', 'favorite food', or 'everything'." }
            },
            "required": ["query"]
          }
        }
      ]
    }]
    """;
}
