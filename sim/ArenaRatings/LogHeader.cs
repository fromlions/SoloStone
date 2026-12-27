using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

// The first line of a game log says what its games were played with. A log is one sample: rows from another seed, other lists or another bot would mix unnoticed, so it is only continued
// by the same ones. The model skips this line and also reads older logs without it.
internal static class LogHeader
{
    internal const char Mark = '#';
    private const string Title = "#ArenaRatings log 1";

    // lists: a folder, or null.
    internal static string For(int seed, string lists, string classicCards)
    {
        string List() => string.Join("", Directory.GetFiles(lists, "*.tsv").OrderBy(Path.GetFileName, StringComparer.Ordinal).Select(file => Path.GetFileName(file) + Hash(File.ReadAllBytes(file))));
        // The compiler gives every build of changed code another version id.
        string program = typeof(LogHeader).Module.ModuleVersionId.ToString() + typeof(SabberStoneCore.Model.Game).Module.ModuleVersionId;
        return string.Join("\t", Title, "seed=" + seed, "lists=" + (lists == null ? "none" : Hash(Encoding.UTF8.GetBytes(List()))), "cards=" + Hash(File.ReadAllBytes(classicCards)),
            "program=" + Hash(Encoding.UTF8.GetBytes(program)));
    }
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).Substring(0, 12).ToLowerInvariant();

    // Stops unless a log that starts with this line can be continued under this header.
    internal static void Require(string path, string firstLine, string header)
    {
        const string Advice = "rite to a new file: the model command takes several logs.";
        if (!firstLine.StartsWith(Title + "\t", StringComparison.Ordinal))
            throw new InvalidOperationException(path + " does not say what its games were played with, so it cannot be continued. W" + Advice);
        Dictionary<string, string> Read(string line) => line.Split('\t').Skip(1).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[^1]);
        var old = Read(firstLine);
        var other = Read(header).Where(x => old.GetValueOrDefault(x.Key) != x.Value).Select(x => $"{x.Key} {old.GetValueOrDefault(x.Key, "unknown")}, now {x.Value}").ToArray();
        if (other.Length > 0) throw new InvalidOperationException($"{path} was played with something else ({string.Join("; ", other)}). Repeat the settings it was started with, or w" + Advice);
    }
}
