using OpenVP.Core;
using OpenVP.Core.Logs;

namespace OpenVP.Tests;

public static class LogStoreTests
{
    static readonly DateTimeOffset T0 = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
    static readonly LogStoreOptions Fast = new() { WriteDelay = TimeSpan.Zero, RetryDelay = TimeSpan.FromMilliseconds(20) };
    /// <summary>Lines stay in the queue: nothing is written until Flush or Dispose.</summary>
    static readonly LogStoreOptions Slow = Fast with { WriteDelay = TimeSpan.FromSeconds(60) };

    static string Dir() => Directory.CreateTempSubdirectory("openvp-logstore").FullName;
    static LogEntry Line(string text, int slot = 1, string level = "Info", DateTimeOffset? at = null, string? detail = null, bool program = false) => new(at ?? T0, slot, level, text, detail, program);
    static LogStore Open(string dir, LogStoreOptions? o = null, DateTimeOffset? now = null) => new(dir, o ?? Fast, () => now ?? T0);
    static void Flush(LogStore s) => Assert.True(s.Flush(TimeSpan.FromSeconds(10)), "everything reaches the disk");
    static string[] Files(string dir) => Directory.GetFiles(Path.Combine(dir, "logs"), "*.jsonl").Order(StringComparer.Ordinal).ToArray();
    static string Texts(LogPage p) => string.Join(",", p.Entries.Select(e => e.Message));
    static string Find(LogStore s, LogQuery q) => Texts(s.Search(q));

    [Test]
    public static void Lines_are_stored_as_json_and_found_after_a_restart()
    {
        var dir = Dir();
        using (var s = Open(dir))
        {
            s.Add(Line("one"));
            s.Add(Line("two \"é\"\nnext", 3, "Error", detail: "at Foo()", program: true));
        }
        var raw = File.ReadAllLines(Files(dir).Single());
        Assert.Equal(2, raw.Length, "a line each, line breaks inside a message escaped");
        using (var doc = System.Text.Json.JsonDocument.Parse(raw[1])) Assert.Equal("Error", doc.RootElement.GetProperty("level").GetString(), "plain JSON");
        using var again = Open(dir);
        again.Add(Line("three"));
        Flush(again);
        var all = again.Search(new LogQuery()).Entries;
        Assert.Equal("3,2,1", string.Join(",", all.Select(e => e.Seq)), "newest first, numbers carry on");
        var two = all[1];
        Assert.Equal(new StoredLogEntry(2, T0, 3, "Error", "two \"é\"\nnext", "at Foo()", true), two, "nothing lost on the way");
        Assert.Equal(1, Files(dir).Length, "a restart on the same day carries on in the same file");
    }

    [Test]
    public static void Filters_work_alone_and_together()
    {
        using var s = Open(Dir());
        s.Add(Line("Projector ON", 1, "Info", T0, program: true));
        s.Add(Line("projector timeout", 1, "Error", T0.AddMinutes(1), "IOException: lamp"));
        s.Add(Line("Display off", 2, "Notice", T0.AddMinutes(2), program: true));
        s.Add(Line("Display lost", 2, "Warning", T0.AddMinutes(3)));
        s.Add(Line("odd", 3, "Chatty", T0.AddMinutes(4)));
        Flush(s);
        Assert.Equal("projector timeout,Projector ON", Find(s, new() { Text = "PROJECTOR" }), "text ignores case");
        Assert.Equal("Projector ON", Find(s, new() { Text = "Projector", MatchCase = true }), "unless told not to");
        Assert.Equal("projector timeout", Find(s, new() { Text = "lamp" }), "the detail is searched too");
        Assert.Equal("Display lost,Display off", Find(s, new() { Text = @"^display (off|lost)$", IsRegex = true }), "regular expression");
        Assert.Equal("", Find(s, new() { Text = "display (off" }), "plain text isn't read as a pattern");
        Assert.Equal("Display lost,projector timeout", Find(s, new() { MinLevel = "warning" }), "level or worse; a made-up level counts as Info");
        Assert.Equal("odd,Display lost,Display off", Find(s, new() { Slots = [2, 3] }), "slots");
        Assert.Equal("", Find(s, new() { Slots = [] }), "no slots allowed is nothing, not everything");
        Assert.Equal("Display off,projector timeout", Find(s, new() { From = T0.AddMinutes(1), To = T0.AddMinutes(2) }), "time range, both ends included");
        Assert.Equal("Display off,Projector ON", Find(s, new() { FromProgramOnly = true }), "from the program");
        Assert.Equal("Projector ON,projector timeout", Find(s, new() { OldestFirst = true, Limit = 2 }), "oldest first");
        Assert.Equal("Display off", Find(s, new() { Text = "display", FromProgramOnly = true, Slots = [2], MinLevel = "Notice" }), "together");
    }

    [Test]
    public static void Bad_queries_are_refused_in_plain_words()
    {
        using var s = Open(Dir());
        s.Add(Line(new string('a', 40) + "!"));
        Assert.Throws<ArgumentException>(() => s.Search(new() { Text = "(", IsRegex = true }));
        Assert.Throws<ArgumentException>(() => s.Search(new() { MinLevel = "loud" }));
        Assert.Throws<ArgumentException>(() => s.Search(new() { Limit = 0 }));
        Assert.Throws<ArgumentException>(() => s.Search(new() { Cursor = "x" }));
        Assert.Throws<ArgumentException>(() => s.Search(new() { Cursor = "after-1" }));
        Assert.Throws<ArgumentException>(() => s.Search(new() { From = T0, To = T0.AddDays(-1) }));
        var e = Assert.Throws<ArgumentException>(() => s.Search(new() { Text = "^(a+)+$", IsRegex = true }));
        Assert.True(e.Message.Contains("too long"), "a runaway pattern is stopped: " + e.Message);
    }

    [Test]
    public static void Pages_cover_every_line_once_in_both_directions_across_files_and_waiting_lines()
    {
        var dir = Dir();
        using (var first = Open(dir))
            for (var i = 1; i <= 60; i++) first.Add(Line("m" + i, at: T0.AddHours(i)));   // three days
        using var s = Open(dir, Slow);
        for (var i = 61; i <= 80; i++) s.Add(Line("m" + i, at: T0.AddHours(i)));
        Assert.True(Files(dir).Length >= 3, "a file per day");
        Assert.Equal(20, s.Status.Queued, "the last ones aren't on disk yet");
        foreach (var oldest in new[] { false, true })
        {
            var got = new List<string>();
            var q = new LogQuery { Limit = 7, OldestFirst = oldest };
            var pages = 0;
            while (true)
            {
                var p = s.Search(q);
                got.AddRange(p.Entries.Select(e => e.Message));
                if (pages++ == 1 && !oldest) { s.Add(Line("late", at: T0.AddHours(81))); Flush(s); }   // new lines and a write in the middle don't shift the pages
                if (!p.More) break;
                q = q with { Cursor = p.NextCursor };
            }
            var want = Enumerable.Range(1, 80).Select(i => "m" + i).ToList();
            if (oldest) want.Add("late"); else want.Reverse();
            Assert.Equal(string.Join(",", want), string.Join(",", got), oldest ? "oldest first" : "newest first");
        }
    }

    [Test]
    public static void The_last_page_says_so_and_an_oldest_first_cursor_picks_up_new_lines()
    {
        using var s = Open(Dir());
        s.Add(Line("a")); s.Add(Line("b"));
        var p = s.Search(new() { Limit = 2 });
        Assert.True(!p.More && p.NextCursor == null, "exactly the limit isn't more");
        Assert.True(s.Search(new() { Limit = 1 }).More, "one is left");
        var tail = s.Search(new() { OldestFirst = true });
        Assert.True(!tail.More && tail.NextCursor != null, "a cursor to come back with");
        Assert.Equal(0, s.Search(new() { OldestFirst = true, Cursor = tail.NextCursor }).Entries.Count, "nothing new");
        s.Add(Line("c"));
        Assert.Equal("c", Find(s, new() { OldestFirst = true, Cursor = tail.NextCursor }), "only the new line");
    }

    [Test]
    public static void Waiting_lines_are_found_before_they_reach_the_disk()
    {
        var dir = Dir();
        using var s = Open(dir, Slow);
        s.Add(Line("waiting"));
        Assert.Equal("waiting", Find(s, new()), "found");
        Assert.Equal(0L, s.Status.Written, "though not written");
        s.Add(Line("bad", level: "Error"));
        Assert.Eventually(() => s.Status.Written == 2, "an error is written at once");
        Assert.Equal("bad,waiting", Find(s, new()), "and nothing shows twice");
    }

    [Test]
    public static void Damaged_and_torn_lines_are_skipped_and_writing_carries_on()
    {
        var dir = Dir();
        using (var s = Open(dir)) { s.Add(Line("a")); s.Add(Line("b")); }
        var file = Files(dir).Single();
        var lines = File.ReadAllLines(file);
        // Rubbish, zeros, a line far too long, valid JSON that isn't a line, a number that can't be, and a line cut off by a power failure.
        File.WriteAllText(file, lines[0] + "\n{rubbish}\n" + new string('\0', 5000) + "\n" + new string('x', 700_000) + "\n[1]\n{\"seq\":99999999,\"message\":\"no\"}\n" + lines[1] + "\n" + lines[1][..20]);
        using var again = Open(dir);
        var before = again.Search(new());
        Assert.Equal("b,a", Texts(before), "the good lines are found");
        Assert.Equal(6, before.Unreadable, "the others counted");
        again.Add(Line("c"));
        Flush(again);
        Assert.Equal("c,b,a", Find(again, new()), "a new line doesn't stick to the torn one");
        var old = again.Search(new() { OldestFirst = true });
        Assert.Equal("a,b,c", Texts(old), "forward too");
        Assert.Equal(6, old.Unreadable, "same count");
        Assert.True(old.Entries[2].Seq > old.Entries[1].Seq, "numbers go up");
    }

    [Test]
    public static void Files_that_arent_ours_are_left_alone_and_a_wholly_damaged_file_is_survived()
    {
        var dir = Dir();
        var logs = Directory.CreateDirectory(Path.Combine(dir, "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "log-notes.jsonl"), "mine");
        File.WriteAllText(Path.Combine(logs, "log-20261399-000000000001.jsonl"), "not a date");
        File.WriteAllBytes(Path.Combine(logs, "log-20260310-000000000005.jsonl"), new byte[3000]);
        using (var s = Open(dir, Fast with { RetentionDays = 1 })) { s.Add(Line("ok")); Flush(s); Assert.Equal("ok", Find(s, new()), "works"); }
        using (var s = Open(dir)) Assert.Equal("ok", Find(s, new()), "after a restart too");
        Assert.Equal("mine", File.ReadAllText(Path.Combine(logs, "log-notes.jsonl")), "untouched");
    }

    [Test]
    public static void Lines_go_in_the_file_of_their_day_even_when_the_clock_jumps()
    {
        var dir = Dir();
        using var s = Open(dir);
        var midnight = new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.Zero);
        s.Add(Line("before", at: midnight.AddSeconds(-1)));
        s.Add(Line("after", at: midnight.AddSeconds(1)));
        s.Add(Line("late", at: midnight.AddSeconds(-2)));
        Flush(s);
        Assert.Equal(2, Files(dir).Length, "a line a moment late doesn't start a file");
        s.Add(Line("future", at: midnight.AddYears(4)));
        s.Add(Line("corrected", at: midnight.AddHours(1)));
        Flush(s);
        Assert.Equal("late,before", Find(s, new() { To = midnight.AddMilliseconds(-1) }), "searching by time doesn't miss the late one");
        Assert.Equal("corrected,after", Find(s, new() { From = midnight, To = midnight.AddDays(1) }), "or the one after the clock was put right");
        Assert.Equal("corrected,future,late,after,before", Find(s, new()), "the order is the order of logging");
    }

    [Test]
    public static void Size_limits_hold_and_the_oldest_lines_go_first()
    {
        var dir = Dir();
        var o = Fast with { MaxFileBytes = LogStoreOptions.MinFileBytes, MaxTotalBytes = LogStoreOptions.MinTotalBytes };
        using var s = Open(dir, o);
        var text = new string('x', 1000);
        for (var i = 0; i < 3000; i++) { s.Add(Line(text + i)); if (i % 500 == 0) Flush(s); }
        Flush(s);
        var sizes = Files(dir).Select(f => new FileInfo(f).Length).ToList();
        Assert.True(sizes.All(x => x <= o.MaxFileBytes), "no file is over its limit: " + sizes.Max());
        Assert.True(sizes.Sum() <= o.MaxTotalBytes, "nor all of them: " + sizes.Sum());
        Assert.True(sizes.Sum() > o.MaxTotalBytes / 2, "but most of the room is used");
        Assert.Equal(sizes.Sum(), s.Status.Bytes, "status agrees with the disk");
        Assert.True(Find(s, new() { Limit = 1 }).EndsWith("x2999"), "the newest is there");
        Assert.True(s.Search(new() { OldestFirst = true, Limit = 1 }).Entries[0].Seq > 1500, "the oldest are gone");
    }

    [Test]
    public static void Old_files_go_by_age_at_start_and_when_the_setting_changes()
    {
        var dir = Dir();
        using (var s = Open(dir)) for (var d = 0; d < 20; d++) s.Add(Line("day" + d, at: T0.AddDays(d)));
        var now = T0.AddDays(19);
        using var again = Open(dir, Fast with { RetentionDays = 10 }, now);
        Assert.Eventually(() => Files(dir).Length == 11, "ten days and today are left");
        Assert.Equal("day9", Texts(again.Search(new() { OldestFirst = true, Limit = 1 })), "the oldest kept");
        again.Configure(Fast with { RetentionDays = 2 });
        Assert.Eventually(() => Files(dir).Length == 3, "a shorter time applies at once");
        Assert.Throws<ArgumentException>(() => again.Configure(Fast with { RetentionDays = 0 }));
        Assert.Equal(2, again.Status.Options.RetentionDays, "a bad setting changes nothing");
    }

    [Test]
    public static void A_disk_that_refuses_never_blocks_and_the_drops_are_reported()
    {
        var dir = Dir();
        var logs = Path.Combine(dir, "logs");
        File.WriteAllText(logs, "a file where the folder should be");
        using var s = Open(dir, Fast with { QueueLimit = 50 });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var kept = Enumerable.Range(0, 5000).Count(i => s.Add(Line("n" + i)));
        Assert.True(sw.ElapsedMilliseconds < 1000, "logging doesn't wait: " + sw.ElapsedMilliseconds);
        Assert.Equal(50, kept, "only what fits is kept");
        Assert.Equal(4950L, s.Status.Dropped, "the rest is counted");
        Assert.Eventually(() => s.Status.LastError != null, "the reason shows");
        Assert.Equal(50, s.Search(new()).Entries.Count, "what waits can still be searched");
        Assert.True(!s.Flush(TimeSpan.FromMilliseconds(50)), "Flush says it didn't work");
        File.Delete(logs);
        Assert.Eventually(() => s.Status is { Written: 51, Queued: 0 }, "it recovers by itself");
        var last = s.Search(new() { Limit = 1 }).Entries[0];
        Assert.True(last.Slot == 0 && last.Level == "Warning" && last.Message.StartsWith("4950 log lines"), "and says what is missing: " + last.Message);
        Assert.True(s.Status.LastError == null, "the error is over");
    }

    [Test]
    public static void Dispose_with_a_dead_disk_ends_and_counts_what_was_lost()
    {
        var dir = Dir();
        File.WriteAllText(Path.Combine(dir, "logs"), "");
        var s = Open(dir, Slow);
        s.Add(Line("a")); s.Add(Line("b"));
        s.Dispose();
        Assert.Equal(2L, s.Status.Dropped, "lost lines are counted");
        Assert.True(!s.Add(Line("c")), "nothing is taken after Dispose");
        s.Dispose();
    }

    [Test]
    public static void Deleting_the_folder_while_running_starts_a_new_file()
    {
        if (OperatingSystem.IsWindows()) return;   // Windows doesn't let go of the open file's name
        var dir = Dir();
        using var s = Open(dir);
        s.Add(Line("a")); Flush(s);
        Directory.Delete(Path.Combine(dir, "logs"), true);
        s.Add(Line("b")); Flush(s);
        Assert.Equal("b", Find(s, new()), "only what is left");
        Assert.Equal(1, Files(dir).Length, "in a new file");
    }

    [Test]
    public static void Only_the_owner_can_read_the_files()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Dir();
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var s = Open(dir)) s.Add(Line("password=1234"));
        var file = Files(dir).Single();
        Assert.Equal(owner, File.GetUnixFileMode(file), "a new file");
        Assert.Equal(owner | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(dir, "logs")), "the folder");
        File.SetUnixFileMode(file, owner | UnixFileMode.OtherRead);
        using (var s = Open(dir)) s.Add(Line("more"));
        Assert.Equal(owner, File.GetUnixFileMode(file), "a file that is carried on");
    }

    [Test]
    public static void Huge_messages_are_cut_and_memory_is_bounded()
    {
        using var s = Open(Dir(), Slow with { QueueLimit = 200_000 });
        s.Add(Line(new string('m', 1_000_000), detail: new string('d', 1_000_000)));
        var e = s.Search(new()).Entries[0];
        Assert.True(e.Message.Length < 9000 && e.Message.EndsWith("more characters)"), "message cut and marked");
        Assert.True(e.Detail!.Length < 17_000, "detail cut");
        var big = new string('q', 8000);
        for (var i = 0; i < 2500; i++) s.Add(Line(big));
        Assert.True(s.Status.Dropped > 0, "the queue is limited in size too, not only in lines");
        Assert.Equal(3, s.Search(new() { MaxChars = 24_100, Text = "q" }).Entries.Count, "a page is limited in size");
    }

    [Test]
    public static void A_search_out_of_time_gives_what_it_has_and_a_cursor_to_go_on()
    {
        using var s = Open(Dir());
        for (var i = 0; i < 5; i++) s.Add(Line("n" + i));
        Flush(s);
        var q = new LogQuery { TimeBudget = TimeSpan.Zero, Text = "n0" };
        var rounds = 0;
        LogPage p;
        do { p = s.Search(q); q = q with { Cursor = p.NextCursor }; Assert.True(++rounds <= 6, "every call gets further"); } while (p.Entries.Count == 0);
        Assert.Equal("n0", Texts(p), "found in the end");
        Assert.True(p.Partial, "marked as partial");
        Assert.True(s.Summarize(new() { TimeBudget = TimeSpan.Zero }) is { Partial: true, Lines: 1 }, "a summary too");
        using var gone = new CancellationTokenSource(); gone.Cancel();
        Assert.Throws<OperationCanceledException>(() => s.Search(new(), gone.Token));
    }

    [Test]
    public static void The_summary_groups_lines_that_differ_only_in_numbers()
    {
        using var s = Open(Dir());
        for (var i = 0; i < 30; i++) s.Add(Line($"Retry {i} to 10.0.0.{i}:23 failed after {i}.5 s", 1, "Warning", T0.AddMinutes(i)));
        for (var i = 0; i < 5; i++) s.Add(Line("Polling", 2, program: true, at: T0.AddHours(1)));
        s.Add(Line("Retry 1 to 10.0.0.1:23 failed after 1.5 s", 2, "Warning"));
        s.Add(Line("Once"));
        var sum = s.Summarize(new());
        var top = sum.Groups[0];
        Assert.Equal("Retry # to #:# failed after # s", top.Pattern, "numbers taken out");
        Assert.True(top is { Count: 30, Slot: 1, Level: "Warning" } && top.First == T0 && top.Last == T0.AddMinutes(29), "count, first and last");
        Assert.Equal("Retry 29 to 10.0.0.29:23 failed after 29.5 s", top.Example, "with the newest as it was");
        Assert.Equal("30,5,1,1", string.Join(",", sum.Groups.Select(g => g.Count)), "most frequent first, slots apart");
        Assert.True(sum is { Lines: 37, OtherLines: 0 }, "all lines counted");
        var one = s.Summarize(new() { Limit = 1, MinLevel = "Warning" });
        Assert.True(one is { Lines: 31, OtherLines: 1 } && one.Groups.Count == 1, "filters and the limit apply");
    }

    [Test]
    public static void The_summary_finds_the_noisy_line_among_thousands_of_different_ones()
    {
        using var s = Open(Dir(), Fast with { QueueLimit = 50_000 });
        static string Word(int i) => new string([(char)('g' + i % 20), (char)('g' + i / 20 % 20), (char)('g' + i / 400 % 20)]);
        for (var i = 0; i < 100; i++) s.Add(Line("noisy " + i));
        for (var i = 0; i < 7000; i++) s.Add(Line("only " + Word(i)));
        var sum = s.Summarize(new() { Limit = 3 });
        Assert.True(sum.Groups[0] is { Pattern: "noisy #", Count: 100 }, "found: " + sum.Groups[0]);
        Assert.Equal(7100L, sum.Lines, "every line counted");
        Assert.Equal(7100L, sum.OtherLines + sum.Groups.Sum(g => g.Count), "none lost in the total");
    }

    [Test]
    public static void Normalize_takes_out_ids_and_keeps_words()
    {
        Assert.Equal("IPID# at # is #- #", LogStore.Normalize("IPID03 at 0x1F is -5- -12"), "numbers, hex and signs");
        Assert.Equal("id # mac # key #", LogStore.Normalize("id 0f8fad5b-d9cb-469f-a165-70867728950e mac 00:1a:2b:3c:4d:5e key deadbeef01"), "ids");
        Assert.Equal("facade decade added", LogStore.Normalize("facade decade added"), "words of hex letters are words");
    }

    [Test]
    public static void Times_can_be_absolute_or_ago()
    {
        Assert.Equal(T0.AddDays(-3), LogQuery.ParseTime("3d", T0)!.Value, "days");
        Assert.Equal(T0.AddMinutes(-15), LogQuery.ParseTime("-15m", T0)!.Value, "minutes");
        Assert.Equal(T0, LogQuery.ParseTime("2026-03-10T12:00:00Z", T0)!.Value, "ISO");
        Assert.True(LogQuery.ParseTime(" ", T0) == null, "empty");
        Assert.Throws<ArgumentException>(() => LogQuery.ParseTime("yesterday", T0));
        Assert.Throws<ArgumentException>(() => LogQuery.ParseTime("9e99d", T0));
    }

    [Test]
    public static void Follows_a_processor_until_detached()
    {
        var dir = Dir();
        using var p = new Processor(dir, 2);
        p.Slot(1).Log("Info", "too early");
        using var s = new LogStore(dir, Fast);
        s.Attach(p);
        Assert.Throws<InvalidOperationException>(() => s.Attach(p));
        p.Slot(2).Log("Error", "from the program", fromProgram: true);
        var e = s.Search(new()).Entries.Single();
        Assert.True(e is { Slot: 2, Level: "Error", Message: "from the program", FromProgram: true }, "stored as logged: " + e);
        s.Detach();
        p.Slot(1).Log("Info", "too late");
        Assert.Equal(1, s.Search(new()).Entries.Count, "no longer followed");
    }

    [Test]
    public static void Many_threads_can_log_while_others_search()
    {
        var dir = Dir();
        var o = Fast with { QueueLimit = 100_000, MaxFileBytes = LogStoreOptions.MinFileBytes };
        using (var s = Open(dir, o))
        {
            var stop = false;
            Exception? failed = null;
            var reader = new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref stop))
                        foreach (var oldest in new[] { true, false })
                        {
                            var seqs = s.Search(new() { OldestFirst = oldest, Limit = 1000 }).Entries.Select(e => e.Seq).ToList();
                            for (var i = 1; i < seqs.Count; i++) if (seqs[i] - seqs[i - 1] != (oldest ? 1 : -1)) throw new Exception($"gap or repeat: {seqs[i - 1]}, {seqs[i]}");
                        }
                }
                catch (Exception e) { failed = e; }
            });
            reader.Start();
            var writers = Enumerable.Range(1, 4).Select(n => new Thread(() => { for (var i = 0; i < 2000; i++) s.Add(Line($"w{n} {i}", n)); })).ToList();
            writers.ForEach(t => t.Start()); writers.ForEach(t => t.Join());
            Flush(s);
            Volatile.Write(ref stop, true); reader.Join();
            Assert.True(failed == null, "searching meanwhile: " + failed);
        }
        using var again = Open(dir, o);
        Assert.True(Files(dir).Length > 1, "over several files");
        var sum = again.Summarize(new());
        Assert.Equal("8000 2000,2000,2000,2000", sum.Lines + " " + string.Join(",", sum.Groups.Select(g => g.Count)), "every line is there once");
    }
}
