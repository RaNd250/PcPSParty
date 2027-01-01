// Runs xbox/core/vectors.json against the C# reducer (the same vectors the Python
// reference model passes). Plain .NET console app: needs the .NET SDK on Windows (or
// anywhere). AUTHORED ON LINUX AND NEVER COMPILED OR RUN.
//
// Usage: dotnet run --project xbox/tests/SquadDock.Core.Conformance [path-to-xbox-dir]
// Exit code 0 = every vector matched, 1 = at least one mismatch or setup error.

using System;
using System.IO;
using System.Text.Json;
using SquadDock.Core;

internal static class Program
{
    private static int Main(string[] args)
    {
        string xbox = args.Length > 0 ? args[0] : FindXboxDirectory();
        if (xbox == null)
        {
            Console.Error.WriteLine("Could not find the xbox/ directory (pass it as the first argument).");
            return 1;
        }

        JsonElement fixtures = Parse(Path.Combine(xbox, "fixtures", "fixtures.json"));
        int defaultParty = fixtures.GetProperty("party").GetArrayLength();
        int defaultFriends = fixtures.GetProperty("friends").GetArrayLength();

        JsonElement vectors = Parse(Path.Combine(xbox, "core", "vectors.json")).GetProperty("vectors");
        int failures = 0;
        int total = 0;

        foreach (JsonElement vector in vectors.EnumerateArray())
        {
            total++;
            string name = vector.GetProperty("name").GetString();
            int party = defaultParty;
            int friends = defaultFriends;
            JsonElement counts;
            if (vector.TryGetProperty("counts", out counts))
            {
                party = counts.GetProperty("party").GetInt32();
                friends = counts.GetProperty("friends").GetInt32();
            }

            AppState state = AppState.Initial(party, friends);
            foreach (JsonElement raw in vector.GetProperty("actions").EnumerateArray())
            {
                string type = raw.GetProperty("type").GetString();
                string screen = null;
                int delta = 0;
                JsonElement value;
                if (raw.TryGetProperty("screen", out value))
                {
                    screen = value.GetString();
                }
                if (raw.TryGetProperty("delta", out value))
                {
                    delta = value.GetInt32();
                }
                state = Reducer.Reduce(state, AppAction.FromWire(type, screen, delta));
            }

            string problem = Compare(state, vector.GetProperty("expect"));
            if (problem != null)
            {
                failures++;
                Console.WriteLine("FAIL  " + name + ": " + problem);
            }
            else
            {
                Console.WriteLine("ok    " + name);
            }
        }

        Console.WriteLine(total + " vectors, " + failures + " failed");
        return (failures == 0 && total > 0) ? 0 : 1;
    }

    private static string Compare(AppState s, JsonElement expect)
    {
        string expectedNotice = expect.GetProperty("notice").ValueKind == JsonValueKind.Null
            ? null
            : expect.GetProperty("notice").GetString();

        if (Wire.ToWire(s.Screen) != expect.GetProperty("screen").GetString())
            return "screen " + Wire.ToWire(s.Screen);
        if (s.FocusIndex != expect.GetProperty("focusIndex").GetInt32())
            return "focusIndex " + s.FocusIndex;
        if (s.ItemCount() != expect.GetProperty("itemCount").GetInt32())
            return "itemCount " + s.ItemCount();
        if (Wire.ToWire(s.Notice) != expectedNotice)
            return "notice " + (Wire.ToWire(s.Notice) ?? "null");
        if (s.TextScale != expect.GetProperty("textScale").GetInt32())
            return "textScale " + s.TextScale;
        if (s.HighContrast != expect.GetProperty("highContrast").GetBoolean())
            return "highContrast " + s.HighContrast;
        if (s.ReduceMotion != expect.GetProperty("reduceMotion").GetBoolean())
            return "reduceMotion " + s.ReduceMotion;
        return null;
    }

    private static JsonElement Parse(string path)
    {
        using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path)))
        {
            return doc.RootElement.Clone();
        }
    }

    private static string FindXboxDirectory()
    {
        DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "core", "vectors.json")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }
}
