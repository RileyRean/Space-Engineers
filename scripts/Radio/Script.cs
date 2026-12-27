/*  RADIO - stations, playlists and a now-playing screen for Sound Blocks and Jukeboxes
 *  Paste everything into its own Programmable Block, on the same ship or base as the speakers.
 *  Put [radio] in the name of one or more Sound Blocks or Jukeboxes, then run "play".
 *
 *  Run arguments:  play | stop | toggle | next | prev | station (next one) | station <name>
 *                  vol + | vol - | vol <0-100> | shuffle | end | list | scan
 *
 *  LCDs: put [radio] in the name of an LCD (or [radio:2] on a cockpit = its 2nd screen).
 *
 *  Stations and track lengths are in this block's Custom Data. Run "scan" after changing them, and
 *  after adding speakers or LCDs. "list" writes every sound the game and your mods offer there.
 *
 *  !! The game does not tell scripts when a track ends or how long it is. Each track gets the default
 *     length until you run "end" at the moment it finishes; the script then remembers its length.
 */

// ---------- SETTINGS ----------
const string Tag           = "radio";  // speakers and screens named [radio] are used
const int    VolumeStep    = 10;       // percent for "vol +" and "vol -"
const double DefaultLength = 180;      // seconds, for tracks without a length in Custom Data
// ------------------------------

const string Ini = "radio", Tracks = "tracks", StationPrefix = "station:";
const string DefaultData =
    "[radio]\n; seconds, for tracks that are not listed under [tracks]\nlength=180\n\n" +
    "; Stations: sound ids separated by commas. * = anything, ! = leave out.\n" +
    "[station:Music]\nplay=*Mus*\n\n" +
    "[station:Everything]\nplay=*, !SoundBlock*\n\n" +
    "; Track lengths, and a name to show if you like:  SoundId=95, My Song\n[tracks]\n";

class Station { public string Name; public List<string> Ids = new List<string>(); }

readonly List<Station> stations = new List<Station>();
readonly List<IMySoundBlock> speakers = new List<IMySoundBlock>();
readonly List<IMyTextSurface> lcds = new List<IMyTextSurface>();
readonly List<int> order = new List<int>();     // play order: indexes into the station's tracks
readonly Dictionary<string, double> lengths = new Dictionary<string, double>();
readonly Dictionary<string, string> names = new Dictionary<string, string>();
readonly MyIni ini = new MyIni();
readonly StringBuilder sb = new StringBuilder();
readonly Random rnd = new Random();

int cur, pos, wait;         // station, place in the order, Update10 ticks left before Play
bool on, shuffle;
double defLen = DefaultLength, elapsed;
DateTime last;
string lcdText, note = "";

public Program()
{
    string station = "", track = "";
    var s = (Storage ?? "").Split('\n');
    if (s.Length == 4) { on = s[0] == "1"; shuffle = s[1] == "1"; station = s[2]; track = s[3]; }
    Scan(station, track);
    if (on) Tune();
    Status();
}

public void Save()
{
    Storage = (on ? "1" : "0") + "\n" + (shuffle ? "1" : "0") + "\n"
        + (stations.Count > 0 ? stations[cur].Name : "") + "\n" + Track();
}

public void Main(string arg, UpdateType src)
{
    if ((src & (UpdateType.Update10 | UpdateType.Update100)) != 0) Tick();
    else { note = ""; Command((arg ?? "").Trim()); }
    Status();
}

void Command(string arg)
{
    int sp = arg.IndexOf(' ');
    string cmd = (sp < 0 ? arg : arg.Substring(0, sp)).ToLower(), rest = sp < 0 ? "" : arg.Substring(sp + 1).Trim();
    switch (cmd)
    {
        case "": case "toggle": if (on) Stop(); else Tune(); break;
        case "play": case "on": Tune(); break;
        case "stop": case "off": Stop(); break;
        case "next": Skip(1); Tune(); break;
        case "prev": Skip(-1); Tune(); break;
        case "station": Choose(rest); break;
        case "vol": Volume(rest); break;
        case "shuffle": shuffle = !shuffle; Order(Track()); break;
        case "end": Learn(); break;
        case "list": ListSounds(); break;
        case "scan":
            for (int i = 0; i < speakers.Count; i++) if (on && !speakers[i].Closed) speakers[i].Stop();
            Scan(stations.Count > 0 ? stations[cur].Name : "", Track());
            if (on) Tune();
            break;
        default: note = "Unknown argument: " + arg; break;
    }
}

// ---------- playing ----------
string Track() { return pos < order.Count ? stations[cur].Ids[order[pos]] : ""; }

double Length(string id) { double d; return lengths.TryGetValue(id, out d) ? d : defLen; }

// Select now, play a moment later. The selected sound and the play order reach the players separately,
// so playing at once can start the previous track for them.
void Tune()
{
    var id = Track();
    on = false; wait = 0; elapsed = 0;
    if (speakers.Count == 0) note = "Put [" + Tag + "] in the name of a Sound Block, then run: scan";
    else if (id == "") note = "No sounds match the stations in Custom Data. Run: list";
    else on = true;
    Runtime.UpdateFrequency = on ? UpdateFrequency.Update10 : UpdateFrequency.None;
    if (!on) return;
    float loop = (float)MathHelper.Clamp(Length(id), 1, 1800);
    for (int i = 0; i < speakers.Count; i++)
    {
        var b = speakers[i];
        if (b.Closed) continue;
        b.Stop();
        b.SelectedSound = id;
        b.LoopPeriod = loop;    // only matters for looping sounds; they'd stop early otherwise
    }
    wait = 3;
}

void Tick()
{
    if (!on) { Runtime.UpdateFrequency = UpdateFrequency.None; return; }
    var now = DateTime.UtcNow;
    if (wait > 0)
    {
        if (--wait > 0) return;
        for (int i = 0; i < speakers.Count; i++) if (!speakers[i].Closed) speakers[i].Play();
        last = now;
        Runtime.UpdateFrequency = UpdateFrequency.Update100;
        return;
    }
    // Real time, because sound keeps its pace when the simulation slows down. A big gap is a paused game.
    elapsed += MathHelper.Clamp((now - last).TotalSeconds, 0, 5);
    last = now;
    if (elapsed >= Length(Track())) { Skip(1); Tune(); }
}

void Stop()
{
    on = false; wait = 0; elapsed = 0;
    Runtime.UpdateFrequency = UpdateFrequency.None;
    for (int i = 0; i < speakers.Count; i++) if (!speakers[i].Closed) speakers[i].Stop();
}

void Skip(int by)
{
    if (order.Count == 0) return;
    pos += by;
    if (pos < 0) pos = order.Count - 1;
    if (pos < order.Count) return;
    var played = stations[cur].Ids[order[order.Count - 1]];
    Order("");
    // A fresh shuffle must not open with the track that just played
    if (shuffle && order.Count > 1 && Track() == played) { int t = order[0]; order[0] = order[1]; order[1] = t; }
}

// Rebuilds the play order. The given track stays current, if the station has it.
void Order(string keep)
{
    order.Clear(); pos = 0;
    if (stations.Count == 0) return;
    var ids = stations[cur].Ids;
    for (int i = 0; i < ids.Count; i++) order.Add(i);
    if (shuffle)
        for (int i = order.Count - 1; i > 0; i--)
        { int j = rnd.Next(i + 1), t = order[i]; order[i] = order[j]; order[j] = t; }
    int at = order.IndexOf(ids.IndexOf(keep));
    if (at < 0) return;
    if (shuffle) { int t = order[0]; order[0] = order[at]; order[at] = t; }
    else pos = at;
}

void Choose(string name)
{
    int found = -1;
    if (name == "")
        for (int i = 1; i <= stations.Count && found < 0; i++)
        { int k = (cur + i) % stations.Count; if (stations[k].Ids.Count > 0) found = k; }
    else
        for (int i = 0; i < stations.Count && found < 0; i++)
            if (stations[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) found = i;
    if (found < 0) { note = name == "" ? "No station has any tracks." : "No station called " + name; return; }
    if (stations[found].Ids.Count == 0) { note = stations[found].Name + " has no tracks."; return; }
    cur = found;
    Order("");
    Tune();
}

void Volume(string to)
{
    int v = Percent();
    int n;
    if (v < 0) { note = "No speakers."; return; }
    if (to == "+") v += VolumeStep;
    else if (to == "-") v -= VolumeStep;
    else if (int.TryParse(to, out n)) v = n;
    else { note = "Use: vol + | vol - | vol <0-100>"; return; }
    v = MathHelper.Clamp(v, 0, 100);
    for (int i = 0; i < speakers.Count; i++) if (!speakers[i].Closed) speakers[i].Volume = v / 100f;
}

int Percent()
{
    for (int i = 0; i < speakers.Count; i++) if (!speakers[i].Closed) return (int)Math.Round(speakers[i].Volume * 100);
    return -1;
}

// ---------- Custom Data ----------
void Scan(string station, string track)
{
    if (Me.CustomData.Trim() == "") Me.CustomData = DefaultData;
    FindLcds();
    speakers.Clear();
    GridTerminalSystem.GetBlocksOfType(speakers, b => b.IsSameConstructAs(Me)
        && b.CustomName.IndexOf("[" + Tag + "]", StringComparison.OrdinalIgnoreCase) >= 0);

    stations.Clear(); lengths.Clear(); names.Clear(); cur = 0; defLen = DefaultLength;
    MyIniParseResult bad;
    if (!ini.TryParse(Me.CustomData, out bad)) note = "Custom Data: " + bad;
    else
    {
        double d = ini.Get(Ini, "length").ToDouble(DefaultLength);
        if (d >= 1) defLen = d;
        var keys = new List<MyIniKey>();
        ini.GetKeys(Tracks, keys);
        for (int i = 0; i < keys.Count; i++)
        {
            var v = ini.Get(keys[i]).ToString();
            int c = v.IndexOf(',');
            if (double.TryParse(c < 0 ? v : v.Substring(0, c), out d) && d >= 1) lengths[keys[i].Name] = d;
            if (c >= 0 && v.Substring(c + 1).Trim() != "") names[keys[i].Name] = v.Substring(c + 1).Trim();
        }
        var sounds = Sounds();
        var secs = new List<string>();
        ini.GetSections(secs);
        for (int i = 0; i < secs.Count; i++)
        {
            if (!secs[i].StartsWith(StationPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var s = new Station { Name = secs[i].Substring(StationPrefix.Length).Trim() };
            Fill(s.Ids, ini.Get(secs[i], "play").ToString(), sounds);
            stations.Add(s);
        }
    }
    int want = stations.FindIndex(s => s.Name == station && s.Ids.Count > 0);
    if (want < 0) want = stations.FindIndex(s => s.Ids.Count > 0);
    if (want > 0) cur = want;
    Order(track);
}

List<string> Sounds()
{
    var all = new List<string>();
    if (speakers.Count > 0) speakers[0].GetSounds(all);
    return all;
}

void Fill(List<string> ids, string list, List<string> sounds)
{
    var parts = list.Split(',', '\n');
    for (int p = 0; p < parts.Length; p++)
    {
        var w = parts[p].Trim();
        bool not = w.StartsWith("!");
        if (not) w = w.Substring(1).Trim();
        if (w == "") continue;
        if (not) ids.RemoveAll(x => Like(x, w));
        else for (int i = 0; i < sounds.Count; i++)
            if (Like(sounds[i], w) && !ids.Contains(sounds[i])) ids.Add(sounds[i]);
    }
}

// Wildcard match, ignoring case. * stands for any text, also none.
bool Like(string text, string mask)
{
    var part = mask.Split('*');
    var no = StringComparison.OrdinalIgnoreCase;
    if (part.Length == 1) return text.Equals(mask, no);
    string first = part[0], end = part[part.Length - 1];
    if (text.Length < first.Length + end.Length || !text.StartsWith(first, no) || !text.EndsWith(end, no)) return false;
    int at = first.Length, stop = text.Length - end.Length;
    for (int i = 1; i < part.Length - 1; i++)
    {
        int f = text.IndexOf(part[i], at, stop - at, no);
        if (f < 0) return false;
        at = f + part[i].Length;
    }
    return true;
}

// "end": the track finished just now, so remember how long it took and go on
void Learn()
{
    var id = Track();
    if (!on || wait > 0 || id == "") { note = "Run this while a track is playing."; return; }
    double t = Math.Round(elapsed + MathHelper.Clamp((DateTime.UtcNow - last).TotalSeconds, 0, 5));
    if (t < 1) { note = "Too early."; return; }
    MyIniParseResult bad;
    if (!ini.TryParse(Me.CustomData, out bad)) { note = "Custom Data: " + bad; return; }
    string name;
    ini.Set(Tracks, id, names.TryGetValue(id, out name) ? t + ", " + name : t.ToString());
    Me.CustomData = ini.ToString();
    lengths[id] = t;
    note = Title(id) + ": saved " + Clock(t);
    Skip(1); Tune();
}

void ListSounds()
{
    var all = Sounds();
    if (all.Count == 0) { note = "No sounds. Is there a [" + Tag + "] speaker? Run: scan"; return; }
    MyIniParseResult bad;
    if (!ini.TryParse(Me.CustomData, out bad)) { note = "Custom Data: " + bad; return; }
    ini.EndContent = "All sounds, written by \"list\":\n" + string.Join("\n", all);
    Me.CustomData = ini.ToString();
    note = all.Count + " sounds written to Custom Data.";
}

// ---------- display ----------
string Title(string id) { string n; return names.TryGetValue(id, out n) ? n : id; }

string Clock(double s) { int t = (int)s; return t / 60 + ":" + (t % 60).ToString("00"); }

void Status()
{
    var id = Track();
    sb.Clear().Append("RADIO  ").Append(on ? "ON" : "OFF").Append('\n');
    if (stations.Count > 0) sb.Append(stations[cur].Name).Append("  ").Append(order.Count > 0 ? pos + 1 : 0)
        .Append('/').Append(order.Count).Append(shuffle ? "  shuffle" : "").Append('\n');
    if (id != "") sb.Append('\n').Append(Title(id)).Append('\n');
    if (on && id != "")
    {
        double len = Length(id);
        int n = (int)(MathHelper.Clamp(elapsed / len, 0, 1) * 20);
        sb.Append('[').Append('|', n).Append('.', 20 - n).Append("]\n").Append(Clock(elapsed)).Append(" / ")
          .Append(lengths.ContainsKey(id) ? "" : "~").Append(Clock(len)).Append('\n');
    }
    int v = Percent();
    if (v >= 0) sb.Append("Volume ").Append(v).Append("%\n");
    if (note != "") sb.Append('\n').Append(note).Append('\n');
    var text = sb.ToString();
    Echo(text);
    if (text == lcdText) return;    // screen text is synced to players, so only send changes
    lcdText = text;
    for (int i = 0; i < lcds.Count; i++) lcds[i].WriteText(text);
}

// Any screen whose block name contains the tag. [TAG] = first screen, [TAG:2] = second screen of a cockpit.
void FindLcds()
{
    lcds.Clear(); lcdText = null;
    var l = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType(l, b => b.CustomName.IndexOf("[" + Tag, StringComparison.OrdinalIgnoreCase) >= 0
        && b.IsSameConstructAs(Me));
    for (int i = 0; i < l.Count; i++)
    {
        var name = l[i].CustomName;
        int a = name.IndexOf("[" + Tag, StringComparison.OrdinalIgnoreCase) + Tag.Length + 1, n = 1;
        int z = name.IndexOf(']', a);
        if (z < 0 || z > a && (name[a] != ':' || !int.TryParse(name.Substring(a + 1, z - a - 1), out n))) continue;
        var s = l[i] as IMyTextSurface; var p = l[i] as IMyTextSurfaceProvider;
        if (s == null && p != null && n >= 1 && n <= p.SurfaceCount) s = p.GetSurface(n - 1);
        if (s == null) continue;
        s.ContentType = ContentType.TEXT_AND_IMAGE;
        lcds.Add(s);
    }
}
