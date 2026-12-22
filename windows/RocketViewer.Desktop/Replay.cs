using System.Text;

namespace RocketViewer;

internal record ReplayPlayer(string Name, int Team, int Score, int Goals, int Assists, int Saves, int Shots);
internal record ReplayGoal(string Player, int Team, int Frame);
internal record Replay(string Path, long Size, long Modified, string Id, string MatchGuid, string Title,
    string Date, string Map, string MatchType, int Blue, int Orange, int Frames, float Fps,
    ReplayPlayer[] Players, ReplayGoal[] Goals)
{
    public override string ToString() => $"{Date}   ·   {Blue} : {Orange}\n{(Title.Length > 0 ? Title : Map)}";

    public static Replay Read(string path)
    {
        using var file = File.OpenRead(path);
        using var input = new BinaryReader(file);
        int length = input.ReadInt32();
        input.ReadUInt32(); // Header CRC
        if (length is < 16 or > 4194304 || file.Length < length + 16) throw new InvalidDataException();
        using var header = new BinaryReader(new MemoryStream(input.ReadBytes(length)));
        int body = input.ReadInt32();
        if (body <= 0 || file.Position + 4 + body > file.Length) throw new InvalidDataException();
        int major = header.ReadInt32(), minor = header.ReadInt32();
        if (major >= 868 && minor >= 18) header.ReadInt32();
        if (!ReadString(header).StartsWith("TAGame.Replay", StringComparison.Ordinal)) throw new InvalidDataException();
        var players = new List<ReplayPlayer>();
        var goals = new List<ReplayGoal>();
        var data = Properties(header, players, goals);
        if (!data.ContainsKey("MapName")) throw new InvalidDataException();
        return new(path, file.Length, File.GetLastWriteTimeUtc(path).Ticks, data.Text("Id"), data.Text("MatchGUID"),
            data.Text("ReplayName"), data.Text("Date"), data.Text("MapName"), data.Text("MatchType"),
            data.Number("Team0Score"), data.Number("Team1Score"), data.Number("NumFrames"),
            data.GetValueOrDefault("RecordFPS") is float fps && float.IsFinite(fps) ? fps : 0,
            players.ToArray(), goals.ToArray());
    }

    private static string ReadString(BinaryReader reader)
    {
        int n = reader.ReadInt32();
        if (n is < -16384 or > 32768) throw new InvalidDataException();
        int count = n < 0 ? -2 * n : n;
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count) throw new EndOfStreamException();
        return (n < 0 ? Encoding.Unicode : Encoding.Latin1).GetString(bytes).TrimEnd('\0');
    }

    private sealed class Fields : Dictionary<string, object>
    {
        public Fields() : base(StringComparer.OrdinalIgnoreCase) { }
        public string Text(string key) => this.GetValueOrDefault(key) as string ?? "";
        public int Number(string key) => this.GetValueOrDefault(key) is int value ? value : 0;
    }

    private static Fields Properties(BinaryReader reader, List<ReplayPlayer>? players = null, List<ReplayGoal>? goals = null)
    {
        var fields = new Fields();
        while (true)
        {
            string key = ReadString(reader);
            if (key == "None") return fields;
            string type = ReadString(reader);
            int size = reader.ReadInt32();
            reader.ReadInt32(); // Array index
            var stream = reader.BaseStream;
            if (size < 0 || size > stream.Length - stream.Position) throw new InvalidDataException();
            switch (type)
            {
                case "IntProperty": fields[key] = reader.ReadInt32(); break;
                case "FloatProperty": fields[key] = reader.ReadSingle(); break;
                case "NameProperty" or "StrProperty": fields[key] = ReadString(reader); break;
                case "BoolProperty": reader.ReadByte(); break;
                case "StructProperty":
                    ReadString(reader); // Struct name precedes the sized payload
                    stream.Position += size;
                    break;
                case "ByteProperty":
                    if (ReadString(reader) == "None") reader.ReadByte();
                    else ReadString(reader);
                    break;
                case "ArrayProperty" when players != null && goals != null && key is "PlayerStats" or "Goals":
                    int count = reader.ReadInt32();
                    if (count is < 0 or > 4096) throw new InvalidDataException();
                    for (int i = 0; i < count; i++)
                    {
                        var row = Properties(reader);
                        if (key == "Goals") goals.Add(new(row.Text("PlayerName"), row.Number("PlayerTeam"), row.Number("frame")));
                        else players.Add(new(row.Text("Name"), row.Number("Team"), row.Number("Score"),
                            row.Number("Goals"), row.Number("Assists"), row.Number("Saves"), row.Number("Shots")));
                    }
                    break;
                default: stream.Position += size; break;
            }
        }
    }
}
