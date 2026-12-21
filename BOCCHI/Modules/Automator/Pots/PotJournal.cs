using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace BOCCHI.Modules.Automator.Pots;

internal sealed class PotReceipts
{
    private ulong first;
    internal int Count { get; private set; }

    internal bool Accept(ulong id, bool interacted)
    {
        if (!interacted || id == 0 || id == first || Count >= 2) return false;
        if (Count++ == 0) first = id;
        return true;
    }
}

internal sealed class PotDay
{
    public int Opened { get; set; }
    public int Bonus { get; set; }
    public int Failed { get; set; }
    public int Missed { get; set; }
    public int NotJoined { get; set; }
    public int Same { get; set; }
    public int Different { get; set; }
    public int Seconds { get; set; }
    public string LastFailure { get; set; } = "";
}

internal sealed class PotJournal
{
    private SortedDictionary<string, PotDay> days = new();
    private Task writer = Task.CompletedTask;
    private string? path;
    private DateTime nextDay;
    private DateTimeOffset lastTick;
    private int unsaved;
    private bool dirty;
    private volatile bool writeFailed;
    public bool Error { get; private set; }
    public bool Unavailable => Error || writeFailed;
    public PotDay Today { get; private set; } = new();
    public PotDay? Yesterday { get; private set; }
    public int Total { get; private set; }
    public int TotalSeconds { get; private set; }
    public double Rate => TotalSeconds < 3600 || Unavailable ? 0 : Total * 3600d / TotalSeconds;

    public void Load(string file)
    {
        if (path != null || Error) return;
        try
        {
            if (File.Exists(file))
            {
                var history = JsonSerializer.Deserialize<SortedDictionary<string, PotDay>>(File.ReadAllText(file));
                if (history == null || history.Any(x => x.Value == null || x.Value.Opened < 0 || x.Value.Seconds < 0))
                    throw new InvalidDataException();
                days = history;
                Total = days.Values.Sum(x => x.Opened);
                TotalSeconds = days.Values.Sum(x => x.Seconds);
            }
            path = file;
        }
        catch (Exception) { Error = true; }
    }

    private void SelectDay(DateTime local)
    {
        if (local < nextDay && local >= nextDay.AddDays(-1)) return;
        nextDay = local.Date.AddDays(1);
        var key = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Yesterday = days.GetValueOrDefault(local.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (!days.TryGetValue(key, out var day)) days[key] = day = new();
        Today = day;
    }

    public void Tick(DateTimeOffset now, bool running)
    {
        SelectDay(now.LocalDateTime);
        if (!running)
        {
            lastTick = default;
            if (dirty) Save();
            return;
        }
        var seconds = lastTick == default ? 0 : (int)(now - lastTick).TotalSeconds;
        if (lastTick != default && seconds == 0) return;
        if (seconds <= 0 || seconds > 5)
        {
            lastTick = now;
            return;
        }
        lastTick = lastTick.AddSeconds(seconds);
        Today.Seconds += seconds;
        TotalSeconds += seconds;
        dirty = true;
        if (++unsaved >= 60) Save();
    }

    public void Finish(DateTimeOffset now, bool opened, string reason, bool bonus = false)
    {
        SelectDay(now.LocalDateTime);
        if (opened) { Today.Opened++; Total++; if (bonus) Today.Bonus++; }
        else
        {
            Today.Failed++;
            Today.LastFailure = now.LocalDateTime.ToString("HH:mm") + " " + reason;
        }
        dirty = true;
        Save();
    }

    internal void RecordMiss(DateTimeOffset now, bool selected)
    {
        SelectDay(now.LocalDateTime);
        if (selected) Today.NotJoined++;
        else Today.Missed++;
        dirty = true;
        Save();
    }

    public void Rotation(DateTimeOffset now, bool same)
    {
        SelectDay(now.LocalDateTime);
        if (same) Today.Same++;
        else Today.Different++;
        dirty = true;
        Save();
    }

    private void Save()
    {
        if (!dirty || path is not { } file || Error) return;
        var content = JsonSerializer.Serialize(days);
        dirty = false;
        unsaved = 0;
        writer = writer.ContinueWith(_ =>
        {
            try
            {
                var directory = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(file + ".tmp", content);
                File.Move(file + ".tmp", file, true);
                writeFailed = false;
            }
            catch (Exception) { writeFailed = true; }
        }, TaskScheduler.Default);
    }

    public void Flush()
    {
        Save();
        writer.GetAwaiter().GetResult();
    }
}
