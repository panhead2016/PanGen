using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using LocalGenerator;

// 1.6.2: History back into the main results pane at launch.  Pure
// selection/identity/wording here; the window wiring is checked
// against the source at the end, and the rendered pane in Wine QA.
public static class Restore162Tests
{
    public static void Run(Action<bool, string> Check)
    {
        JsonObject Entry(string file, string route = "extend", bool exists = true,
            string? id = null) => new()
        {
            ["id"] = id ?? Guid.NewGuid().ToString("N"),
            ["file"] = file, ["route"] = route, ["exists"] = exists,
            ["output_dir"] = @"C:\PanGen\output",
            ["prompt"] = "a quiet dock at dusk",
            ["timestamp"] = "2026-12-16T01:23:45-06:00",
            ["native_generation_resolution"] = new JsonArray(2496, 704),
            ["final_file_resolution"] = new JsonArray(3754, 1056),
            ["model"] = "Qwen-Image 2.1", ["seed"] = 42,
        };
        string FileOf(JsonObject c) => NativeJson.Str(c, "file") ?? "";

        // The cap is the pane's own, newest win, pane order out.
        var many = Enumerable.Range(0, 5000)
            .Select(i => Entry($"f{i:D4}.png")).ToList();   // f0000 newest
        var plan = NativeHistoryRestore.Select(many);
        Check(NativeHistoryRestore.RestoreCap == NativeResultCard.MaxCards
              && plan.Cards.Count == 60 && plan.Total == 5000
              && FileOf(plan.Cards[0]) == "f0000.png"
              && FileOf(plan.Cards[^1]) == "f0059.png"
              && plan.Note.StartsWith("Latest 60 finished images restored — History has all "
                  + 5000.ToString("N0", CultureInfo.CurrentCulture) + " records."),
              "1.6.2 restore: 5,000 records become the newest 60, newest first, History named");
        Check(NativeHistoryRestore.Select(many, cap: 3).Cards.Select(FileOf)
                  .SequenceEqual(new[] { "f0000.png", "f0001.png", "f0002.png" })
              && NativeHistoryRestore.Select(many, cap: 0).Cards.Count == 0
              && NativeHistoryRestore.Select(new List<JsonObject>()).Note == "",
              "1.6.2 restore: explicit cap, zero cap and empty History");

        // Missing files are skipped and the pane fills past them;
        // one older than the pane is History's label, not counted.
        var gaps = new List<JsonObject> { Entry("gone-new.png", exists: false) };
        gaps.AddRange(Enumerable.Range(0, 60).Select(i => Entry($"k{i:D2}.png")));
        gaps.Add(Entry("gone-old.png", exists: false));
        var gapPlan = NativeHistoryRestore.Select(gaps);
        Check(gapPlan.Cards.Count == 60 && gapPlan.MissingSkipped == 1
              && gapPlan.Note.Contains("1 missing file was skipped; its record stays in History.")
              && gapPlan.Cards.All(c => !FileOf(c).StartsWith("gone-")),
              "1.6.2 restore: missing skipped, pane fills past it, older missing not an alarm");
        var absent = Entry("absent.png"); absent.Remove("exists");
        Check(NativeHistoryRestore.Select(new[] { absent }).Cards.Count == 0
              && NativeHistoryRestore.Select(new[]
              {
                  Entry("../escape.png"), Entry(".hidden.png"), Entry("photo.jpg"),
                  Entry("a/b.png"), new JsonObject { ["route"] = "extend", ["exists"] = true },
              }).Cards.Count == 0,
              "1.6.2 restore: no exists, a path, a dotfile, a non-PNG or no file is never a card");

        // Batch results are ordinary records: a whole batch comes
        // back in the order it finished, failures were never recorded.
        var batch = Enumerable.Range(0, 12).Reverse().Select(i =>
        {
            var e = Entry($"batch-{i:D2}.png");
            e["source_name"] = $"photo{i}.jpg";
            return e;
        }).ToList();
        Check(NativeHistoryRestore.Select(batch).Cards.Select(FileOf)
                  .SequenceEqual(Enumerable.Range(0, 12).Reverse().Select(i => $"batch-{i:D2}.png")),
              "restore: batch results included, latest finished first");

        // Duplicates: newest record wins by id or by the name every
        // route addresses, and a missing newest never lets an older
        // same-named record in with the wrong folder's preview.
        var newer = Entry("same.png"); newer["output_dir"] = @"D:\new";
        var older = Entry("same.png"); older["output_dir"] = @"C:\old";
        var sameId = Entry("renamed.png", id: NativeJson.Str(newer, "id"));
        var dupPlan = NativeHistoryRestore.Select(new[] { newer, older, sameId });
        var goneFirst = NativeHistoryRestore.Select(new[]
            { Entry("same.png", exists: false), older });
        Check(dupPlan.Cards.Count == 1
              && NativeJson.Str(dupPlan.Cards[0], "output_dir") == @"D:\new"
              && goneFirst.Cards.Count == 0 && goneFirst.MissingSkipped == 1,
              "1.6.2 restore: one card per result, newest wins, missing newest blocks the twin");

        // Identity across the restore/session seam: ids, or the file
        // name when an old record has no result id to match.
        var restored = Entry("wall.png", id: new string('a', 32));
        restored["result_id"] = new string('a', 32);
        var arrival = new JsonObject
        {
            ["file"] = "wall.png", ["result_id"] = new string('a', 32),
            ["history_id"] = new string('a', 32), ["output_dir"] = @"C:\PanGen\output",
        };
        var oldRecord = Entry("old.png");   // uuid record id, no result_id
        Check(NativeHistoryRestore.SameResult(
                  NativeHistoryRestore.IdentityKeys(restored),
                  NativeHistoryRestore.IdentityKeys(arrival))
              && NativeHistoryRestore.SameResult(
                  NativeHistoryRestore.IdentityKeys(oldRecord),
                  NativeHistoryRestore.IdentityKeys(new JsonObject
                      { ["file"] = "OLD.png", ["result_id"] = new string('b', 32) }))
              && !NativeHistoryRestore.SameResult(
                  NativeHistoryRestore.IdentityKeys(restored),
                  NativeHistoryRestore.IdentityKeys(Entry("other.png")))
              && NativeHistoryRestore.IdentityKeys(new JsonObject()).Length == 0,
              "1.6.2 restore: resumed arrival matches its restored card by id or name, others do not");

        // Kinds, from the record: Cut out a logo is not the legacy
        // Logo screen, and an unknown route is a plain Result.
        var logo = Entry("logo.png", "logo");
        logo["output"] = "logo"; logo["intermediate_file"] = "logo-klein.png";
        logo["trim_logo"] = true;
        var legacy = Entry("legacy.png", "logo"); legacy["output"] = "wide";
        Check(NativeHistoryRestore.CardKind(logo) == "logo"
              && NativeHistoryRestore.CardKind(legacy) == "create"
              && NativeHistoryRestore.CardKind(Entry("g.png", "general")) == "create"
              && NativeHistoryRestore.CardKind(Entry("u.png", "something_new")) == "result"
              && new[] { "extend", "edit", "mask_edit", "background", "upscale", "create" }
                  .All(r => NativeHistoryRestore.CardKind(Entry(r + ".png", r)) == r),
              "1.6.2 restore: logo/legacy/unknown kinds decided from the record");

        // Normalization keeps everything the card buttons need: the
        // record's own folder and id, companions, sizes, result id.
        logo["output_dir"] = @"E:\logos";
        logo["result_id"] = new string('c', 32);
        var logoCard = NativeHistoryRestore.Select(new[] { logo }).Cards[0];
        var wallCard = NativeHistoryRestore.Select(new[] { Entry("ultra.png") }).Cards[0];
        Check(NativeJson.Str(logoCard, "kind") == "logo"
              && NativeJson.Str(logoCard, "history_id") == NativeJson.Str(logo, "id")
              && NativeJson.Str(logoCard, "output_dir") == @"E:\logos"
              && NativeJson.Str(logoCard, "intermediate_file") == "logo-klein.png"
              && NativeJson.Str(logoCard, "result_id") == new string('c', 32)
              && NativeUpscale.IsUltrawideFrame(
                  NativeJson.Size(wallCard["final_file_resolution"])),
              "1.6.2 restore: folder, record id and companions kept; ultrawide still 7680-eligible");

        // Full-resolution state re-judged against disk now, never
        // the claim recorded when the wallpaper was made.
        JsonObject State(bool? available, string? recorded = "stored", bool generation = true)
        {
            var e = Entry("state.png");
            if (generation) e["generation_id"] = new string('d', 32);
            if (available != null) e["wallpaper_state_available"] = available;
            e["wallpaper_state"] = recorded;
            return NativeHistoryRestore.Select(new[] { e }).Cards[0];
        }
        var upscaled = Entry("big.png", "upscale");
        upscaled["upscale_method"] = "wallpaper_state";
        var plainUp = Entry("plain-big.png", "upscale");
        Check(NativeText.ResultMeta(State(true)).Contains("full-resolution upscale data stored")
              && NativeText.ResultMeta(State(false))
                  .Contains("cleared or missing — plain upscale only")
              && NativeText.ResultMeta(State(null, recorded: null, generation: false))
                  .Contains("plain upscale only (no full-resolution wallpaper data)")
              && NativeText.ResultMeta(State(null, recorded: "missing", generation: false))
                  .Contains("upscale data could not be stored")
              && NativeText.ResultMeta(NativeHistoryRestore.Select(new[] { upscaled }).Cards[0])
                  .Contains("full-resolution wallpaper layers")
              && NativeText.ResultMeta(NativeHistoryRestore.Select(new[] { plainUp }).Cards[0])
                  .Contains("finished pixels only"),
              "1.6.2 restore: stored/cleared/plain/missing and upscale layers all honest");

        // The date/prompt line a run heading would have carried.
        var longPrompt = Entry("long.png");
        longPrompt["prompt"] = string.Join(" ", Enumerable.Repeat("harbour", 40));
        var blank = Entry("blank.png"); blank["prompt"] = ""; blank["timestamp"] = "not a date";
        Check(NativeHistoryRestore.MetaLine(wallCard).Contains("2026")
              && NativeHistoryRestore.MetaLine(wallCard).Contains("a quiet dock at dusk")
              && NativeHistoryRestore.MetaLine(longPrompt).Length < 140
              && NativeHistoryRestore.MetaLine(longPrompt).EndsWith("…")
              && NativeHistoryRestore.MetaLine(blank) == "(background only)",
              "1.6.2 restore: date and capped prompt, no guessed date, blank prompt named");

        // Before / after only where a stored original really is.
        var stored = State(true); stored["result_id"] = new string('d', 32);
        var cleared = State(false); cleared["result_id"] = new string('d', 32);
        var up = Entry("up.png", "upscale");
        up["generation_id"] = new string('d', 32);
        up["result_id"] = new string('e', 32);
        up["wallpaper_state_available"] = true;
        Check(NativeHistoryRestore.StoredOriginalId(stored) == new string('d', 32)
              && NativeHistoryRestore.StoredOriginalId(cleared) == null
              && NativeHistoryRestore.StoredOriginalId(
                  NativeHistoryRestore.Select(new[] { up }).Cards[0]) == null
              && NativeHistoryRestore.StoredOriginalId(wallCard) == null,
              "1.6.2 restore: stored original only for a wallpaper whose data is still there");
        JsonObject Original(int w, int h, int x = 1013, int y = 0, int pw = 706, int ph = 1056) => new()
        {
            ["generation_final_size"] = new JsonArray(w, h),
            ["source_placement"] = new JsonObject
                { ["x"] = x, ["y"] = y, ["width"] = pw, ["height"] = ph },
        };
        Check(NativeHistoryRestore.VerifiedPlacement(Original(3754, 1056), (3754, 1056))
                  == (1013, 0, 706, 1056)
              && NativeHistoryRestore.VerifiedPlacement(Original(3754, 1056), (7680, 2160)) == null
              && NativeHistoryRestore.VerifiedPlacement(
                  Original(3754, 1056, x: 3700), (3754, 1056)) == null
              && NativeHistoryRestore.VerifiedPlacement(new JsonObject(), (3754, 1056)) == null
              && NativeHistoryRestore.VerifiedPlacement(Original(3754, 1056), null) == null,
              "1.6.2 restore: exact rectangle only for this file's own frame, never a guess");

        Check(NativeHistoryRestore.Select(new[] { Entry("one.png") }).Note
                  == "1 finished image restored from History."
              && NativeHistoryRestore.Select(new[]
                  { Entry("a.png"), Entry("b.png", exists: false), Entry("c.png", exists: false) })
                  .Note.Contains("2 missing files were skipped"),
              "1.6.2 restore: singular and missing-count wording");

        // Window wiring: one builder, launch never awaited, one
        // layout pass, bounded thumbnails, no duplicate card.
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "windows", "NativeApp.cs")))
            root = Directory.GetParent(root)!.FullName;
        string app = File.ReadAllText(Path.Combine(root, "windows", "NativeApp.cs"));
        string restore = app[app.IndexOf("private async Task RestoreResultsAsync()")..];
        restore = restore[..restore.IndexOf("/// Remove record only")];
        Check(app.IndexOf("OfferResume();") < app.IndexOf("_ = RestoreResultsAsync();")
              && app.Contains("if (!_backendFailed) _ = RestoreResultsAsync();")
              && restore.Contains("attempt >= 3")
              && restore.Contains("await Task.Run(async () =>")
              && restore.Contains("await Task.Yield();")
              && restore.Contains("BuildResultCard(card,")
              && app.Contains("var parts = BuildResultCard(result, before, routeKind);")
              && restore.Split("LayoutRight();").Length == 2
              && restore.Contains("_resultsLayoutKey = null;")
              && restore.Contains("SetChildIndex")
              && restore.Contains("new SemaphoreSlim(3)")
              && restore.Contains("fullFallback: false")
              && restore.Contains("newest thumbnails first") && !restore.Contains("Reverse()")
              && app.Contains("NativeHistoryRestore.SameResult(c.Identity, keys)")
              && app.Contains("Preview could not be loaded")
              && app.Contains("before / after was not guessed")
              && app.Contains("PruneRestoredHeading();"),
              "1.6.2 wiring: unawaited after resume, retries, shared builder, one layout, 3 thumbs");

        // 2.0 in-place (2026-12-18): no run heading rows in Results
        // and no scroll-to-bottom; a failure banner takes the top
        // slot a new card takes and trims oldest-last like the cards.
        string failure = app[app.IndexOf("private void AddFailure")..];
        failure = failure[..failure.IndexOf("/// One built card")];
        Check(!app.Contains("AddRunTitle") && !app.Contains("\"run-title\"")
              && !app.Contains("ScrollResults")
              && failure.Contains("SetChildIndex(label")
              && failure.Contains("GetChildIndex(_resultsEmpty) + 1")
              && failure.Contains("TakeLast")
              && failure.Contains("_resultsScroll.SyncScrollbars(0)"),
              "2.0 no-headings: no run-title controls, failure banner at the top");

        // Independent review (2026-12-16): corrupt types and overflow.
        // A record whose fields are the wrong types still selects by
        // its one safe name and reads back without throwing; huge
        // numbers never wrap into a plausible size or rectangle.
        var corrupt = new JsonObject
        {
            ["id"] = 42, ["file"] = "corrupt.png", ["exists"] = true,
            ["route"] = new JsonArray(1), ["prompt"] = 123,
            ["timestamp"] = new JsonObject(), ["settings"] = "nope",
            ["seed"] = "x", ["result_id"] = "", ["transparent_file"] = "",
            ["final_file_resolution"] = new JsonArray("x", new JsonObject()),
            ["native_generation_resolution"] = new JsonArray(4294967296L + 3754, 1056),
        };
        var corruptCard = NativeHistoryRestore.Select(new[] { corrupt }).Cards[0];
        Check(NativeJson.Str(corruptCard, "kind") == "result"
              && NativeHistoryRestore.MetaLine(corruptCard) == "(no prompt)"
              && NativeText.ResultMeta(corruptCard).Contains("Native ?")
              && NativeJson.Size(corruptCard["native_generation_resolution"]) == null
              && NativeJson.Int(new JsonObject { ["x"] = 3000000000L }, "x") == null
              && NativeHistoryRestore.StoredOriginalId(corruptCard) == null,
              "1.6.2 review: non-string fields, empty ids and wrapped sizes never throw or pass");
        Check(NativeHistoryRestore.VerifiedPlacement(
                  Original(3754, 1056, x: 2000000000, pw: 2000000000), (3754, 1056)) == null
              && NativeHistoryRestore.VerifiedPlacement(
                  Original(3754, 1056, y: 2000000000, ph: 2000000000), (3754, 1056)) == null,
              "1.6.2 review: rectangle sums cannot overflow into the frame");
        string panels = File.ReadAllText(Path.Combine(root, "windows", "NativePanels.cs"));
        Check(restore.Contains("_removedResults.Contains")
              && restore.Contains("_historyCleared")
              && restore.Contains("dropped.Parts.Card.Dispose()")
              && restore.Contains("History restore skipped a card")
              && app.Contains("doomed.Count == 0 && string.IsNullOrWhiteSpace(historyId)")
              && app.Contains("is { Length: > 0 } transparent")
              && app.Contains("size no longer matches its recorded frame")
              && panels.Contains("_recordRemoved?.Invoke(id)")
              && panels.Contains("_recordRemoved?.Invoke(null)"),
              "1.6.2 review wiring: delete/remove/clear cannot be resurrected, dropped cards disposed");
    }
}
