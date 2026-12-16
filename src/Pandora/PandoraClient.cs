using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace PandoraMini.Pandora;

public sealed class PandoraException : Exception
{
    public int Code { get; }
    public PandoraException(int code, string message) : base(message) => Code = code;
    public bool IsBadLogin => Code == 1002;
}

public sealed record Station(string Id, string Name, string Token, string? ArtUrl, bool IsQuickMix);

public sealed record AudioStream(string Url, int Bitrate, string Encoding);

public sealed class Track
{
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public required string Album { get; init; }
    public string? ArtUrl { get; init; }
    public required string TrackToken { get; init; }
    public required string StationToken { get; init; }
    public required IReadOnlyList<AudioStream> Streams { get; init; }
    public bool Liked { get; set; }
    public string? DetailUrl { get; init; }
    public DateTime FetchedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Client for Pandora's JSON API v5 (the "tuner" API used by Pandora's own older apps,
/// and by Hermes, pianobar and pydora). Request bodies are Blowfish-encrypted with the
/// partner keys; the session re-authenticates on its own when the token expires.
/// </summary>
public sealed class PandoraClient
{
    const string Endpoint = "https://tuner.pandora.com/services/json/";
    const string PartnerUser = "android";
    const string PartnerPassword = "AC7IBG09A3DTSYM4R41UJWL07VLN8JI7";
    const string DeviceModel = "android-generic";
    static readonly byte[] EncryptKey = Encoding.ASCII.GetBytes("6#26FRL$ZWD");
    static readonly byte[] DecryptKey = Encoding.ASCII.GetBytes("R=U!LH$O2B#");

    static readonly HttpClient Http = CreateHttp();

    string? partnerId, partnerAuthToken, userId, userAuthToken;
    long timeOffset;
    string? username, password;
    readonly Dictionary<string, string> stationTokens = new();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("PandoraMini/0.1");
        return h;
    }

    public bool IsSignedIn => userAuthToken != null;

    public async Task LoginAsync(string user, string pass)
    {
        username = user;
        password = pass;
        userAuthToken = null;
        await PartnerLoginAsync();
        var body = new JsonObject
        {
            ["loginType"] = "user",
            ["username"] = user,
            ["password"] = pass,
            ["partnerAuthToken"] = partnerAuthToken,
            ["syncTime"] = SyncTime(),
        };
        var r = await RawCallAsync("auth.userLogin", body, encrypt: true,
            $"auth_token={Uri.EscapeDataString(partnerAuthToken!)}&partner_id={partnerId}");
        userId = r.GetProperty("userId").GetString();
        userAuthToken = r.GetProperty("userAuthToken").GetString();
    }

    public void Logout()
    {
        username = password = null;
        userAuthToken = userId = null;
        stationTokens.Clear();
    }

    async Task PartnerLoginAsync()
    {
        var body = new JsonObject
        {
            ["username"] = PartnerUser,
            ["password"] = PartnerPassword,
            ["deviceModel"] = DeviceModel,
            ["version"] = "5",
            ["includeUrls"] = true,
        };
        var r = await RawCallAsync("auth.partnerLogin", body, encrypt: false, null);
        partnerId = r.GetProperty("partnerId").GetString();
        partnerAuthToken = r.GetProperty("partnerAuthToken").GetString();
        timeOffset = DecryptSyncTime(r.GetProperty("syncTime").GetString()!) - Now();
    }

    public async Task<IReadOnlyList<Station>> GetStationsAsync()
    {
        var r = await CallAsync("user.getStationList", new JsonObject { ["includeStationArtUrl"] = true });
        var list = new List<Station>();
        foreach (var s in r.GetProperty("stations").EnumerateArray())
        {
            var st = new Station(
                Str(s, "stationId") ?? "",
                Str(s, "stationName") ?? "Station",
                Str(s, "stationToken") ?? "",
                Str(s, "artUrl"),
                s.TryGetProperty("isQuickMix", out var q) && q.ValueKind == JsonValueKind.True);
            stationTokens[st.Id] = st.Token;
            list.Add(st);
        }
        return list
            .OrderByDescending(s => s.IsQuickMix)
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<Track>> GetPlaylistAsync(Station station)
    {
        var r = await CallAsync("station.getPlaylist", new JsonObject
        {
            ["stationToken"] = station.Token,
            ["additionalAudioUrl"] = "HTTP_128_MP3",
        });
        var tracks = new List<Track>();
        foreach (var item in r.GetProperty("items").EnumerateArray())
        {
            var trackToken = Str(item, "trackToken");
            if (string.IsNullOrEmpty(trackToken)) continue; // ads and other non-song items

            var streams = new List<AudioStream>();
            if (item.TryGetProperty("audioUrlMap", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var q in map.EnumerateObject())
                {
                    var url = Str(q.Value, "audioUrl");
                    if (string.IsNullOrEmpty(url)) continue;
                    int.TryParse(Str(q.Value, "bitrate"), out var br);
                    streams.Add(new AudioStream(url, br, Str(q.Value, "encoding") ?? ""));
                }
            }
            if (item.TryGetProperty("additionalAudioUrl", out var extra))
            {
                if (extra.ValueKind == JsonValueKind.String && extra.GetString() is { Length: > 0 } u)
                    streams.Add(new AudioStream(u, 128, "mp3"));
                else if (extra.ValueKind == JsonValueKind.Array)
                    foreach (var e in extra.EnumerateArray())
                        if (e.GetString() is { Length: > 0 } u2) streams.Add(new AudioStream(u2, 128, "mp3"));
            }
            streams = streams.GroupBy(s => s.Url).Select(g => g.First()).OrderByDescending(s => s.Bitrate).ToList();
            if (streams.Count == 0) continue;

            var stationId = Str(item, "stationId");
            tracks.Add(new Track
            {
                Title = Str(item, "songName") ?? "Unknown song",
                Artist = Str(item, "artistName") ?? "Unknown artist",
                Album = Str(item, "albumName") ?? "",
                ArtUrl = Str(item, "albumArtUrl") is { Length: > 0 } art ? art : station.ArtUrl,
                TrackToken = trackToken,
                StationToken = stationId != null && stationTokens.TryGetValue(stationId, out var tok) ? tok : station.Token,
                Streams = streams,
                DetailUrl = Str(item, "songDetailUrl"),
                Liked = item.TryGetProperty("songRating", out var rating) && rating.ValueKind == JsonValueKind.Number && rating.GetInt32() == 1,
            });
        }
        return tracks;
    }

    public Task AddFeedbackAsync(Track track, bool positive) =>
        CallAsync("station.addFeedback", new JsonObject
        {
            ["stationToken"] = track.StationToken,
            ["trackToken"] = track.TrackToken,
            ["isPositive"] = positive,
        });

    public Task SleepSongAsync(Track track) =>
        CallAsync("user.sleepSong", new JsonObject { ["trackToken"] = track.TrackToken });

    /// <summary>Authenticated call; signs in again once if the session expired.</summary>
    async Task<JsonElement> CallAsync(string method, JsonObject body)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (userAuthToken == null)
            {
                if (username == null || password == null) throw new PandoraException(1001, "Not signed in.");
                await LoginAsync(username, password);
            }
            var b = (JsonObject)body.DeepClone();
            b["userAuthToken"] = userAuthToken;
            b["syncTime"] = SyncTime();
            try
            {
                return await RawCallAsync(method, b, encrypt: true,
                    $"auth_token={Uri.EscapeDataString(userAuthToken!)}&partner_id={partnerId}&user_id={userId}");
            }
            catch (PandoraException ex) when (attempt == 0 && ex.Code is 1001 or 13)
            {
                userAuthToken = null; // expired token or clock drift: sign in again and retry
            }
        }
    }

    static async Task<JsonElement> RawCallAsync(string method, JsonObject body, bool encrypt, string? query)
    {
        var url = Endpoint + "?method=" + method + (query != null ? "&" + query : "");
        var json = body.ToJsonString();
        using var content = new StringContent(encrypt ? Encrypt(json) : json, Encoding.UTF8, "text/plain");
        using var resp = await Http.PostAsync(url, content);
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (Str(root, "stat") != "ok")
        {
            var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1;
            throw new PandoraException(code, Str(root, "message") ?? "Pandora returned an error.");
        }
        return root.TryGetProperty("result", out var result) ? result.Clone() : default;
    }

    public static string Describe(Exception ex) => ex switch
    {
        PandoraException { Code: 1002 } => "Pandora didn't accept that email and password.",
        PandoraException { Code: 1003 } => "Pandora says this account can't listen right now.",
        PandoraException { Code: 1039 } => "Pandora's song limit for now was reached. Try another station or wait a bit.",
        PandoraException { Code: 1006 } => "That station no longer exists.",
        PandoraException p => p.Message,
        HttpRequestException or TaskCanceledException => "Can't reach Pandora. Check the connection.",
        _ => ex.Message,
    };

    long SyncTime() => Now() + timeOffset;
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    static string Encrypt(string s)
    {
        var data = Encoding.UTF8.GetBytes(s);
        var buf = new byte[(data.Length + 7) / 8 * 8];
        Array.Copy(data, buf, data.Length);
        var bf = new BlowfishEngine();
        bf.Init(true, new KeyParameter(EncryptKey));
        for (var i = 0; i < buf.Length; i += 8) bf.ProcessBlock(buf, i, buf, i);
        return Convert.ToHexStringLower(buf);
    }

    internal static long DecryptSyncTime(string hex)
    {
        var buf = Convert.FromHexString(hex);
        var bf = new BlowfishEngine();
        bf.Init(false, new KeyParameter(DecryptKey));
        for (var i = 0; i + 8 <= buf.Length; i += 8) bf.ProcessBlock(buf, i, buf, i);
        // first 4 bytes are junk, the rest is the server's unix time as ASCII digits
        var digits = new string(Encoding.ASCII.GetString(buf, 4, buf.Length - 4).TakeWhile(char.IsAsciiDigit).ToArray());
        return long.Parse(digits);
    }
}
