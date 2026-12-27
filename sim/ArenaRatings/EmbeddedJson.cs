using System.IO;
using System.Text.Json;
using MiniJSON;

// What DraftValues.cs asks of the plugin's class of this name, whose own file (RecipeLibrary.cs) would bring half the plugin along.
internal static class EmbeddedJson
{
    internal static object Parse(string text)
    {
        // MiniJSON accepts malformed text, so a strict reader looks first.
        JsonDocument.Parse(text).Dispose();
        return Json.Deserialize(text);
    }

    internal static JsonNode Object(object value) => value as JsonNode ?? throw new InvalidDataException("Expected an object.");
    internal static JsonList Array(object value) => value as JsonList ?? throw new InvalidDataException("Expected a list.");
    internal static string Text(JsonNode row, string key) => row.TryGetValue(key, out object value) ? value as string : null;
    internal static int? Integer(JsonNode row, string key) => row.TryGetValue(key, out object value) ? (int)(long)value : null;
}
