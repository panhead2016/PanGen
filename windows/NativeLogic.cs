using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalGenerator;

// Pure logic for the native window: no WinForms, no HTTP, so this file can
// be compiled into the Linux test project as-is.  Field names here are the
// Python backend's exact vocabulary (app/wallpaper_app.py decide_route,
// the workers, and the payload the old embedded page built) -- do not
// "tidy" them.

public sealed class NativeSettings
{
    public string Action { get; set; } = "auto";       // effective: auto/edit/create/extend/mask_edit/upscale/background/logo
    public string Output { get; set; } = "auto";
    public string Resolution { get; set; } = "standard";
    public string? Model { get; set; }
    public int Attempts { get; set; } = 1;
    public long? Seed { get; set; }
    public int? Steps { get; set; }
    public double Guidance { get; set; } = 30;
    public bool Transparent { get; set; }
    public bool Ultrawide7680 { get; set; }
    public bool AutoFallback { get; set; } = true;
    public List<string> AlsoMake { get; set; } = new();
    public int MaskFeather { get; set; } = 4;
    public string UpscaleScale { get; set; } = "2";
    public int? UpscaleWidth { get; set; }
    public string UpscaleModel { get; set; } = "realesrgan";
    public string BackgroundMethod { get; set; } = "ai";
    /// Cut out a logo: crop the empty transparent margins off the
    /// finished PNG.  On by default, and an old settings file with
    /// no trim_logo key therefore loads exactly that way.
    public bool TrimLogo { get; set; } = true;
    /// Edit / Cut out a logo / Create models, each its own pick and
    /// never the wallpaper Model.  Null is a real value: nobody
    /// picked explicitly, so the backend's dynamic default decides
    /// (and a pack downloaded later can change it).  A string is an
    /// explicit pick, respected even when its files are missing.
    /// The three picks are never shared: choosing Qwen for Create
    /// says nothing about Edit or Cut out a logo, or the reverse.
    public string? EditModel { get; set; }
    public string? LogoModel { get; set; }
    public string? CreateModel { get; set; }
    /// Wallpaper placement for vertical sizes (2.0.4): "whole" keeps
    /// the whole photo in the frame (the gaps are generated); "large"
    /// scales the photo up to about 65% of the frame height and
    /// trims what falls outside the sides.  PlacementOffset is the
    /// horizontal window position for "large", 0 = keep the left,
    /// 1 = keep the right.  The backend's vocabulary exactly
    /// (placement / placement_offset in SETTINGS_KEYS).
    public string Placement { get; set; } = "whole";
    public double PlacementOffset { get; set; } = 0.5;
    /// Wallpaper engine (2.1.0): "qwen" (staged whole-scene) or
    /// "flux_fill" (FLUX.1 Fill, one pass over the whole canvas).
    /// The Model pick stays the concrete route; the engine is the
    /// family it belongs to, kept in sync by the composer.
    public string Engine { get; set; } = "qwen";

    public NativeSettings Clone() => new()
    {
        Action = Action, Output = Output, Resolution = Resolution, Model = Model,
        Attempts = Attempts, Seed = Seed, Steps = Steps, Guidance = Guidance,
        Transparent = Transparent, Ultrawide7680 = Ultrawide7680,
        AutoFallback = AutoFallback, AlsoMake = new List<string>(AlsoMake),
        MaskFeather = MaskFeather, UpscaleScale = UpscaleScale,
        UpscaleWidth = UpscaleWidth, UpscaleModel = UpscaleModel,
        BackgroundMethod = BackgroundMethod, TrimLogo = TrimLogo,
        EditModel = EditModel, LogoModel = LogoModel, CreateModel = CreateModel,
        Placement = Placement, PlacementOffset = PlacementOffset,
        Engine = Engine,
    };

    // The one settings shape saved prompts, history tweak and the saved
    // batch queue all speak (Python SETTINGS_KEYS).
    public JsonObject ToJson() => new()
    {
        ["action"] = Action,
        ["output"] = Output,
        ["resolution"] = Resolution,
        ["model"] = Model,
        ["attempts"] = Attempts,
        ["seed"] = Seed,
        ["steps"] = Steps,
        ["guidance"] = Guidance,
        ["transparent"] = Transparent,
        ["ultrawide_7680"] = Ultrawide7680,
        ["auto_fallback"] = AutoFallback,
        ["alsomake"] = new JsonArray(AlsoMake.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["mask_feather"] = MaskFeather,
        ["upscale_scale"] = UpscaleScale,
        ["upscale_width"] = UpscaleWidth,
        ["upscale_model"] = UpscaleModel,
        ["background_method"] = BackgroundMethod,
        ["trim_logo"] = TrimLogo,
        ["edit_model"] = EditModel,
        ["logo_model"] = LogoModel,
        ["create_model"] = CreateModel,
        ["placement"] = Placement,
        ["placement_offset"] = PlacementOffset,
        ["engine"] = Engine,
    };

    /// Overlay a settings object from the backend onto a copy of this one.
    /// Unknown/missing keys keep the current value, like applySettings did;
    /// seed and steps are honoured even when explicitly null (blank box).
    public NativeSettings With(JsonObject? s)
    {
        var r = Clone();
        if (s == null) return r;
        if (NativeJson.Str(s, "action") is { } a) r.Action = a;
        if (NativeJson.Str(s, "output") is { } o) r.Output = o;
        if (NativeJson.Str(s, "resolution") is { } res) r.Resolution = res;
        if (s.ContainsKey("model")) r.Model = NativeJson.Str(s, "model");
        if (NativeJson.Int(s, "attempts") is { } att and > 0) r.Attempts = Math.Min(6, att);
        if (s.ContainsKey("seed")) r.Seed = NativeJson.Long(s, "seed");
        if (s.ContainsKey("steps")) r.Steps = NativeJson.Int(s, "steps");
        if (NativeJson.Double(s, "guidance") is { } g and > 0) r.Guidance = g;
        if (NativeJson.Bool(s, "transparent") is { } t) r.Transparent = t;
        if (NativeJson.Bool(s, "ultrawide_7680") is { } u) r.Ultrawide7680 = u;
        if (NativeJson.Bool(s, "auto_fallback") is { } f) r.AutoFallback = f;
        if (s["alsomake"] is JsonArray also)
            r.AlsoMake = also.OfType<JsonValue>()
                .Select(v => v.TryGetValue<string>(out var x) ? x : null)
                .Where(x => x != null && NativeCatalog.FixedOutputs.Contains(x))
                .Select(x => x!).ToList();
        if (NativeJson.Int(s, "mask_feather") is { } mf) r.MaskFeather = Math.Clamp(mf, 0, 16);
        if (NativeJson.Str(s, "upscale_scale") is { } us) r.UpscaleScale = us;
        else if (NativeJson.Int(s, "upscale_scale") is { } usi) r.UpscaleScale = usi.ToString(CultureInfo.InvariantCulture);
        if (NativeJson.Int(s, "upscale_width") is { } uw and > 0) r.UpscaleWidth = uw;
        if (NativeJson.Str(s, "upscale_model") is { } um) r.UpscaleModel = um;
        if (NativeJson.Str(s, "background_method") is { } bm) r.BackgroundMethod = bm;
        if (NativeJson.Bool(s, "trim_logo") is { } trim) r.TrimLogo = trim;
        // Present null means dynamic again; absent keeps the current
        // value here -- callers that know a file predates these
        // picks say so through NativeEditModel.Legacy, never by
        // guessing in With.
        if (s.ContainsKey("edit_model"))
            r.EditModel = NativeEditModel.Valid(NativeJson.Str(s, "edit_model"));
        if (s.ContainsKey("logo_model"))
            r.LogoModel = NativeEditModel.Valid(NativeJson.Str(s, "logo_model"));
        if (s.ContainsKey("create_model"))
            r.CreateModel = NativeEditModel.Valid(NativeJson.Str(s, "create_model"));
        if (NativeJson.Str(s, "placement") is { } pl)
            r.Placement = pl is "large" or "whole" ? pl : "whole";
        if (NativeJson.Double(s, "placement_offset") is { } po)
            r.PlacementOffset = Math.Clamp(po, 0.0, 1.0);
        if (NativeJson.Str(s, "engine") is { } en)
            r.Engine = en is "flux_fill" or "qwen" or "klein9b" or "krea2" or "full_frame" or "ideogram" or "moss" ? en : "qwen";
        return r;
    }
}

/// The composer's placement geometry, mirroring the backend's
/// fit_whole_photo / fit_large_subject (app/wallpaper_app.py) so the
/// preview overlay shows exactly the window generation will keep.
/// Rectangles are (x, y, width, height); a Large placement's x is
/// negative -- the photo overflows the frame's sides on purpose.
public static class NativePlacement
{
    public const string Whole = "whole";
    public const string Large = "large";
    public const double LargeHeightFraction = 0.65;

    /// Final pixel size of the fixed outputs (the composer's cards).
    public static (int W, int H)? FrameSize(string? key) => key switch
    {
        "iphone" => (1320, 2860),
        "ipad" => (1320, 1760),
        "ultrawide" => (3754, 1056),
        "mac" => (3024, 1964),
        _ => null,
    };

    public static bool IsVertical(string? key) => key is "iphone" or "ipad";

    private static int Round(double v) => (int)Math.Round(v);

    public static System.Drawing.Rectangle FitWhole(
        (int W, int H) source, (int W, int H) frame, bool bottomAnchor)
    {
        double scale = Math.Min((double)frame.W / source.W,
                                (double)frame.H / source.H);
        int w = Math.Max(1, Round(source.W * scale));
        int h = Math.Max(1, Round(source.H * scale));
        int y = bottomAnchor ? frame.H - h : (frame.H - h) / 2;
        return new System.Drawing.Rectangle((frame.W - w) / 2, y, w, h);
    }

    /// (placed, visible, fellBack): the photo scaled to
    /// LargeHeightFraction of the frame height, bottom-anchored,
    /// its kept window slid by offset (0 = left, 1 = right, clamped
    /// so the photo always covers the full frame width).  Falls
    /// back to the whole placement when scaling up gains nothing or
    /// the source cannot cover the width at that height.
    public static (System.Drawing.Rectangle Placed,
                   System.Drawing.Rectangle Visible, bool FellBack)
        FitLarge((int W, int H) source, (int W, int H) frame, double offset)
    {
        var whole = FitWhole(source, frame, bottomAnchor: true);
        double targetScale = LargeHeightFraction * frame.H / source.H;
        double wholeScale = Math.Min((double)frame.W / source.W,
                                     (double)frame.H / source.H);
        if (targetScale <= wholeScale || source.W * targetScale < frame.W)
            return (whole, whole, true);
        int w = Round(source.W * targetScale);
        int h = Round(source.H * targetScale);
        double clamped = Math.Clamp(offset, 0.0, 1.0);
        int x = -Round(clamped * (w - frame.W));
        int y = frame.H - h;
        var placed = new System.Drawing.Rectangle(x, y, w, h);
        var visible = new System.Drawing.Rectangle(0, y, frame.W, h);
        return (placed, visible, false);
    }

    public static (System.Drawing.Rectangle Placed,
                   System.Drawing.Rectangle Visible, bool FellBack)
        Resolve((int W, int H) source, (int W, int H) frame,
                bool bottomAnchor, string? mode, double offset)
    {
        if (mode == Large && bottomAnchor)
            return FitLarge(source, frame, offset);
        var whole = FitWhole(source, frame, bottomAnchor);
        return (whole, whole, false);
    }
}

/// The backend-owned edit/logo/create catalog, read, never
/// mirrored: keys, labels, notes, installed state and dynamic
/// defaults all come from /health + /ui-info rows.  This class only
/// answers "which row does this pick mean" and the legacy rules for
/// files written before these picks existed.
public static class NativeEditModel
{
    public const string Qwen = "qwen_edit";
    public const string Klein = "klein_edit";

    public static string? Valid(string? key) =>
        key is Qwen or Klein ? key : null;

    public static List<JsonObject> Rows(JsonObject? payload) =>
        payload?["edit_models"] is JsonArray rows
            ? rows.OfType<JsonObject>()
                  .Where(r => Valid(NativeJson.Str(r, "key")) != null).ToList()
            : new List<JsonObject>();

    public static JsonObject? Row(IEnumerable<JsonObject> rows, string? key) =>
        rows.FirstOrDefault(r => NativeJson.Str(r, "key") == key);

    public static string DefaultKey(IEnumerable<JsonObject> rows, string kind)
    {
        var list = rows.ToList();
        var field = kind switch
        {
            "logo" => "default_logo",
            "create" => "default_create",
            _ => "default_edit",
        };
        return NativeJson.Str(list.FirstOrDefault(
                   r => NativeJson.Bool(r, field) == true), "key")
               ?? (Row(list, Klein) != null ? Klein
                   : NativeJson.Str(list.FirstOrDefault(), "key") ?? Klein);
    }

    /// An explicit pick exactly as picked (missing or wrong-profile
    /// included -- the backend refuses it plainly), else the row the
    /// backend marked default for this kind.
    public static string Effective(string? explicitKey,
        IEnumerable<JsonObject> rows, string kind) =>
        Valid(explicitKey) ?? DefaultKey(rows, kind);

    public static string Label(IEnumerable<JsonObject> rows, string? key) =>
        NativeJson.Str(Row(rows, key), "label")
        ?? (key == Qwen ? "Qwen" : "Klein (fast)");

    public static string Short(string? key) => key == Qwen ? "Qwen" : "Klein";

    /// "Qwen intermediate (opaque)" / "Klein intermediate (opaque)"
    /// from what a result or history entry recorded; an entry from
    /// before 1.6 was Klein, exactly.
    public static string IntermediateLabel(JsonObject? x) =>
        NativeJson.Str(x, "intermediate_label") is { Length: > 0 } label
            ? label
            : Short(NativeJson.Str(x, "logo_model_key")
                    ?? NativeJson.Str(x, "stage1_model_key")
                    ?? NativeJson.Str(x, "edit_model_key"))
              + " intermediate (opaque)";

    /// Before backend rows/profile arrive there is no unavailable
    /// model to report: a neutral loading (or backend-error) picker,
    /// never a red 8GB refusal invented from the default profile.
    public static (string Label, string Note)? PendingPicker(
        int rowCount, bool backendFailed) => rowCount > 0 ? null
        : backendFailed
            ? ("Models unavailable — backend not answering",
               "PanGen could not reach its local backend, so the profile and models are not known yet. Close PanGen and start it again.")
            : ("Loading models…",
               "Checking the profile and installed models…");

    /// Only the pick this work can actually run, made concrete.
    /// Edit pins Edit, Cut out a logo pins Logo, Create pins Create,
    /// and Auto pins whichever of Edit/Create the refreshed route
    /// landed on (or Edit when no route is known yet, when Edit is
    /// still a possible landing; Create is pinned only once the
    /// work is known to be Create).  Wallpaper and the tools leave
    /// dynamic picks dynamic, so an unrelated preset or queue cannot
    /// freeze a default.  When the backend route named the model,
    /// that exact key wins over any rows the window loaded earlier:
    /// displayed = executed.  The route names Edit/Logo in
    /// edit_model_key and Create in create_model_key, hence the two
    /// routed keys; each is read only for its own kind of work.
    public static NativeSettings Concrete(NativeSettings settings,
        IEnumerable<JsonObject> rows, string? routeKind = null,
        string? routeEditKey = null, string? routeCreateKey = null)
    {
        var list = rows.ToList();
        var r = settings.Clone();
        string? relevant = settings.Action switch
        {
            "logo" => "logo",
            "edit" => "edit",
            "create" => "create",
            "auto" => string.IsNullOrWhiteSpace(routeKind)
                      || routeKind == "edit" ? "edit"
                      : routeKind == "create" ? "create" : null,
            _ => null,
        };
        if (relevant == null) return r;
        if (relevant == "create")
        {
            string? routedCreate = routeKind == "create"
                ? Valid(routeCreateKey) : null;
            r.CreateModel = routedCreate
                ?? Effective(settings.CreateModel, list, "create");
            return r;
        }
        string? routed = routeKind == relevant ? Valid(routeEditKey) : null;
        if (relevant == "logo")
            r.LogoModel = routed ?? Effective(settings.LogoModel, list, "logo");
        else
            r.EditModel = routed ?? Effective(settings.EditModel, list, "edit");
        return r;
    }

    /// A saved prompt or queue written before these picks existed
    /// ran Klein for Edit, Cut out a logo and Create, exactly -- an
    /// absent field there is history, not a dynamic default waiting
    /// to become Qwen.  (Old UI state is the opposite: absent stays
    /// dynamic, so launch restore never calls this.)  Auto gets
    /// Klein for both its edit and its create landing; Extend and
    /// the tools never had one of these models to pin.
    public static NativeSettings Legacy(JsonObject? raw, NativeSettings applied)
    {
        var r = applied.Clone();
        if (raw == null) return r;
        if (!raw.ContainsKey("logo_model") && r.Action == "logo")
            r.LogoModel = Klein;
        if (!raw.ContainsKey("edit_model") && r.Action is "edit" or "auto")
            r.EditModel = Klein;
        if (!raw.ContainsKey("create_model") && r.Action is "create" or "auto")
            r.CreateModel = Klein;
        return r;
    }
}

/// Upscale defaults, mirrored from app/wallpaper_app.py
/// (is_ultrawide_upscale_frame / default_upscale_scale).  One smaller
/// 32:9 frame -- PanGen's own 3754x1056 Extend result above all --
/// defaults to panhead2016's exact 7680x2160 monitor file, from the same
/// native 4x model pass the full-4x option keeps.  iPhone, iPad,
/// portrait and every batch default to 2x.
public static class NativeUpscale
{
    public const string Ultrawide7680 = "ultrawide7680";

    public static bool IsUltrawideFrame((int W, int H)? size)
    {
        if (size is not { } d || d.W <= 0 || d.H <= 0) return false;
        return d.W < 7680 && d.H < 2160
            && 7680 <= d.W * 4 && 2160 <= d.H * 4
            && Math.Abs(((double)d.W / d.H) / (32d / 9d) - 1) <= 0.01;
    }

    public static string DefaultScale((int W, int H)? size, int batchCount) =>
        batchCount == 0 && IsUltrawideFrame(size) ? Ultrawide7680 : "2";

    /// 1.6.1 structured route plan -- never parsed back out of note text.
    public static (int W, int H)? PlanFinal(JsonObject? route) =>
        NativeJson.Size(NativeJson.Obj(route, "upscale_plan")?["final_size"]);
    public static string? PlanMethod(JsonObject? route) =>
        NativeJson.Str(NativeJson.Obj(route, "upscale_plan"), "method")
        ?? NativeJson.Str(NativeJson.Obj(route, "upscale_identification"), "method");
    public static string MethodLabel(JsonObject? route, bool batch) => batch
        ? "each photo checked"
        : PlanMethod(route) == "wallpaper_state"
            ? "full-resolution wallpaper data" : "finished pixels only";
    public static bool IsResultId(string? value) =>
        value is { Length: 32 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static string HistoryStateLabel(JsonObject entry) =>
        NativeJson.Str(entry, "generation_id") is not { Length: > 0 }
            ? "Plain upscale only (no full-resolution wallpaper data for this result)"
            : NativeJson.Bool(entry, "wallpaper_state_available") == false
                ? "Plain upscale only (the full-resolution wallpaper data was cleared or is missing)"
                : "Full-resolution upscale data stored (native frame + your original, local app-data)";
    public static string StorageLabel(JsonObject? data) => data == null ? ""
        : $"Wallpaper upscale data: {NativeText.Bytes(NativeJson.Long(data, "total_bytes"))} "
          + $"({NativeJson.Long(data, "generations") ?? 0} wallpapers, "
          + $"{NativeJson.Long(data, "originals") ?? 0} copied originals, "
          + $"{NativeJson.Long(data, "sidecars") ?? 0} sidecars). "
          + "Several MB per Qwen wallpaper, FLUX can be more; 2,000 can be many GB, potentially tens. It never leaves this PC.";
    public const string ClearConfirmation =
        "Clear wallpaper upscale data? Your PNGs, History and sidecars stay. The stored native frames and copied originals are deleted, future upscales use the finished pixels only, and this cannot be undone.";
}

/// When the upscale default may speak, and when it must shut up.  A
/// default is offered once per new single input or new batch; a manual
/// dropdown change, a saved prompt, a history tweak or a restored
/// queue settles that context, so relayouts and route refreshes can
/// never override panhead2016's explicit 2x / full 4x / custom choice.  An
/// explicit choice made with no image present binds to the next input
/// instead of being thrown away by its default.
public sealed class UpscaleChoiceState
{
    private string? _settledContext;
    private bool _explicitForNextInput;

    public string? DefaultFor(string context, (int W, int H)? size, int batchCount)
    {
        if (context == "none" || _settledContext == context) return null;
        _settledContext = context;
        if (_explicitForNextInput) { _explicitForNextInput = false; return null; }
        return NativeUpscale.DefaultScale(size, batchCount);
    }

    public void MarkExplicit(string context)
    {
        if (context == "none") { _explicitForNextInput = true; _settledContext = null; }
        else { _explicitForNextInput = false; _settledContext = context; }
    }
}

public static class NativeJson
{
    public static string? Str(JsonObject? o, string k) =>
        o != null && o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static bool? Bool(JsonObject? o, string k) =>
        o != null && o[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    public static long? Long(JsonObject? o, string k)
    {
        if (o == null || o[k] is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        return null;
    }
    // Range-checked, never wrapped: a corrupt 4294967296+3754 must
    // not come back as 3754 and pass a size or rectangle check.
    public static int? Int(JsonObject? o, string k) =>
        Long(o, k) is { } l && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;
    public static double? Double(JsonObject? o, string k)
    {
        if (o == null || o[k] is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        return null;
    }
    public static JsonObject? Obj(JsonObject? o, string k) => o?[k] as JsonObject;
    public static JsonArray? Arr(JsonObject? o, string k) => o?[k] as JsonArray;
    private static long? ValueLong(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        return null;
    }
    public static (int W, int H)? Size(JsonNode? n)
    {
        if (n is JsonArray a && a.Count == 2
            && ValueLong(a[0]) is { } w && ValueLong(a[1]) is { } h
            && w is >= int.MinValue and <= int.MaxValue
            && h is >= int.MinValue and <= int.MaxValue)
            return ((int)w, (int)h);
        return null;
    }
    public static string SizeText(JsonNode? n) => Size(n) is { } s ? $"{s.W}x{s.H}" : "?";
}

public static class NativeCatalog
{
    public static readonly string[] FixedOutputs = { "iphone", "ipad", "ultrawide", "mac", "3840", "2560", "1920" };
    public static readonly string[] ShapeOutputs = { "square", "landscape", "portrait" };
    public static readonly string[] ToolActions = { "mask_edit", "upscale", "background", "logo" };

    // Output picker, in picker order. "original" gets its exact dimensions
    // appended by the form when an image is present.
    public static readonly (string Key, string Label)[] Outputs =
    {
        ("auto", "Auto"),
        ("original", "Original size"),
        ("iphone", "iPhone 1320x2860"),
        ("ipad", "iPad 1320x1760"),
        ("ultrawide", "Ultrawide 3754x1056"),
        ("mac", "Mac 3024x1964"),
        ("3840", "3840x2160"),
        ("2560", "2560x1440"),
        ("1920", "1920x1080"),
        ("square", "Square (Create)"),
        ("landscape", "Landscape (Create)"),
        ("portrait", "Portrait (Create)"),
    };

    public static string OutputLabel(string key) =>
        Outputs.FirstOrDefault(o => o.Key == key).Label ?? key;

    public static bool IsImageFile(string path) =>
        new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // Natural ordering ("photo2" before "photo10"), matching the old
    // localeCompare(numeric:true) closely enough for a photo folder.
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int i0 = i, j0 = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[i0..i].TrimStart('0'); var nb = b[j0..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

/// panhead2016's task-first window, mapped onto the backend's unchanged
/// actions (app/wallpaper_app.py decide_route).  The four tasks he sees
/// are Make wallpaper / Edit image / Create image / Upscale; Just the
/// logo, Paint an area and Remove background are modes of Edit image,
/// and Auto lives in Advanced.  Nothing the backend could do is
/// dropped: saved prompts, history tweaks and restored queues still
/// speak the action names
/// (auto/edit/create/extend/mask_edit/upscale/background/logo),
/// and TaskForAction + EditModeForAction + ActionFor round-trip every
/// one of them back to itself.  An unknown or blank action or task
/// reads as Auto, never as a crash or a guessed tool.
///
/// Size groups follow decide_route, not wishful thinking:
///  - Extend (wallpaper) accepts the fixed frames or Auto only;
///    Original and the Create shapes are refused there, so they are
///    not offered.  Auto means a frame named in the prompt, else iPhone.
///  - Create accepts the shapes, the fixed frames or Auto (= Square);
///    Original is refused, and an input image is ignored outright.
///  - Edit, Paint an area and Remove background are always the
///    original size, Cut out a logo starts from that frame (trimming
///    the empty transparent margins is what may make the final PNG
///    smaller), and Upscale keeps the image's own shape -- the
///    backend only notes a picked frame as ignored -- so neither task
///    gets a size picker; OutputFor supplies the honest value.  Auto
///    never routes to Cut out a logo: it is a mode panhead2016's dad picks
///    on purpose, not a guess from prompt wording.
///  - Auto keeps the whole old catalog in Advanced, Original and the
///    shapes included, because which of them applies depends on
///    whether an image is present and the route note says so.
public static class NativeTasks
{
    /// The wallpaper background prompt, prefilled only into an empty box.
    public const string BackgroundPrompt =
        "the same scene and background continuing naturally in every direction, "
        + "matching the exact location, architecture, landscape, furniture, "
        + "surfaces, colors, lighting, shadows, perspective, focus, depth of "
        + "field, and photographic grain, realistic geometry and scale, plain "
        + "uncluttered continuation, no unrelated objects, text, logos, or "
        + "repeated elements";

    /// The pre-v6 prefill.  "Empty background" contradicted the
    /// backend's edge-completion instruction, so an exact copy restored
    /// from History or a saved queue is shown as the current prefill.
    /// Anything else, including an edited copy, is the user's own text.
    public const string OldBackgroundPrompt =
        "the same empty background continuing naturally in every direction, "
        + "matching the exact location, architecture, landscape, furniture, "
        + "surfaces, colors, lighting, shadows, perspective, focus, depth of "
        + "field, and photographic grain, realistic geometry and scale, plain "
        + "uncluttered continuation, no unrelated objects, text, logos, or "
        + "repeated elements";

    /// The four tasks on the main screen, in screen order.  Auto is not
    /// one of them; it is tucked in Advanced.
    public static readonly string[] PrimaryTasks = { "wallpaper", "edit", "create", "upscale" };
    /// Edit modes in screen order: a 2x2 grid, with Cut out a logo
    /// beside Whole image on the top row where a dad dropping a
    /// pinball screenshot finds it without hunting, and the two
    /// older tools under them.
    public static readonly string[] EditModes = { "whole", "logo", "mask_edit", "background" };

    // Primary size buttons, then the "More sizes" combo.  Every fixed
    // frame is in one or the other for both tasks; see the class note
    // for why Original is in neither.
    public static readonly string[] WallpaperPrimarySizes = { "iphone", "ipad", "ultrawide", "mac" };
    public static readonly string[] WallpaperMoreSizes = { "3840", "2560", "1920", "auto" };
    public static readonly string[] CreatePrimarySizes =
        { "square", "landscape", "portrait", "iphone", "ipad", "ultrawide", "mac" };
    public static readonly string[] CreateMoreSizes = { "3840", "2560", "1920", "auto" };
    /// Auto's Advanced combo: the full old output catalog, picker order.
    public static readonly string[] AutoSizes =
        NativeCatalog.Outputs.Select(o => o.Key).ToArray();

    private static string Key(string? value) => (value ?? "").Trim().ToLowerInvariant();


    private static string Task(string? task)
    {
        var t = Key(task);
        return t is "wallpaper" or "edit" or "create" or "upscale" ? t : "auto";
    }

    /// Old backend action -> the task that owns it now.
    public static string TaskForAction(string? action) => Key(action) switch
    {
        "extend" => "wallpaper",
        "edit" or "logo" or "mask_edit" or "background" => "edit",
        "create" => "create",
        "upscale" => "upscale",
        _ => "auto",   // auto itself, blank, or anything unknown
    };

    /// Backend action -> Edit image mode.  Only the three edit tools
    /// have a mode of their own; everything else is the whole image.
    public static string EditModeForAction(string? action) => Key(action) switch
    {
        "logo" => "logo",
        "mask_edit" => "mask_edit",
        "background" => "background",
        _ => "whole",
    };

    /// Task (and Edit mode) -> the backend's effective action, exactly
    /// the vocabulary settings, /route and /unified already speak.
    public static string ActionFor(string task, string? editMode = null) => Task(task) switch
    {
        "wallpaper" => "extend",
        "edit" => Key(editMode) switch
        {
            "logo" => "logo",
            "mask_edit" => "mask_edit",
            "background" => "background",
            _ => "edit",   // whole, blank, or anything unknown
        },
        "create" => "create",
        "upscale" => "upscale",
        _ => "auto",
    };

    public static string TaskLabel(string task) => Task(task) switch
    {
        "wallpaper" => "Wallpaper",
        "edit" => "Edit",
        "create" => "Create",
        "upscale" => "Upscale",
        _ => "Auto",
    };

    public static string EditModeLabel(string? editMode) => Key(editMode) switch
    {
        "logo" => "Cut out a logo",
        "mask_edit" => "Paint an area",
        "background" => "Remove background",
        _ => "Change something",
    };

    /// Prefill the background prompt into an empty box only.  Anything
    /// panhead2016 typed, pasted or restored comes back character for
    /// character, surrounding spaces included.
    public static string PrefillWallpaperPrompt(string? current) =>
        string.IsNullOrWhiteSpace(current) || current.Trim() == OldBackgroundPrompt
            ? BackgroundPrompt : current;

    /// What the prompt card calls an empty box (2.2.5).  It used to
    /// say "No prompt yet", which is not true when auto-describe
    /// applies: an empty Wallpaper box is not prompt-less, the
    /// captioner writes its prompt at generation.  Where
    /// auto-describe cannot apply (off, or a task it never runs
    /// for) the box is simply empty, and the card says just that.
    public static string EmptyPromptName(bool autoDescribeApplies) =>
        autoDescribeApplies
            ? "Empty — auto-describe will write the prompt" : "Empty";

    /// Upscale and Remove background show no prompt box (the backend
    /// says so in its route notes); every other task, Auto included,
    /// shows one.  Showing is not requiring -- see RequiresPrompt.
    public static bool ShowsPrompt(string task, string? editMode = null) => Task(task) switch
    {
        "upscale" => false,
        "edit" => Key(editMode) != "background",
        _ => true,
    };

    /// Whether Generate must refuse a blank prompt box for a route
    /// the backend already decided.  Cut out a logo is deliberately
    /// not here: its box is extra instructions, and leaving it blank
    /// is the whole one-press point.  Extend's blank box is the
    /// background-only run, and the deterministic tools have no
    /// prompt at all.
    public static bool RequiresPrompt(string? route) =>
        Key(route) is "edit" or "create" or "mask_edit";

    /// Where the prompt box's words are remembered.  One slot per
    /// task was not enough once Edit grew a mode whose box is
    /// optional: the wallpaper prefill must never leak into Just the
    /// logo, and typed logo instructions must survive a trip to
    /// Whole image and back.  Whole image keeps the old "edit" key,
    /// so a ui-state file from before the mode existed still loads
    /// its edit prompt in the right place.
    public static string PromptKey(string task, string? editMode = null) =>
        Task(task) == "edit" && Key(editMode) is "logo" or "mask_edit" or "background"
            ? "edit:" + Key(editMode)
            : Task(task);

    /// Every prompt slot ui-state may carry; anything else in the
    /// file is not a slot this window knows.
    public static readonly string[] PromptKeys =
        { "wallpaper", "edit", "edit:logo", "edit:mask_edit", "edit:background",
          "create", "upscale", "auto" };

    /// Create is text-to-image and the backend ignores an input image
    /// outright, so its main flow shows no drop area.  (Hiding the area
    /// is the window's call; an image already loaded need not be thrown
    /// away, it just takes no part in a Create run.)
    public static bool ShowsImage(string task) => Task(task) != "create";

    /// Wallpaper, Edit and Upscale are refused by the backend without
    /// an image; Create never wants one and Auto works either way.
    public static bool RequiresImage(string task) =>
        Task(task) is "wallpaper" or "edit" or "upscale";

    /// Size buttons for a task; Auto, Edit and Upscale have none.
    public static string[] PrimarySizesFor(string task) => Task(task) switch
    {
        "wallpaper" => WallpaperPrimarySizes,
        "create" => CreatePrimarySizes,
        _ => Array.Empty<string>(),
    };

    /// The "More sizes" combo for a task.  Auto's is the whole catalog;
    /// Edit and Upscale pick no size at all.
    public static string[] MoreSizesFor(string task) => Task(task) switch
    {
        "wallpaper" => WallpaperMoreSizes,
        "create" => CreateMoreSizes,
        "auto" => AutoSizes,
        _ => Array.Empty<string>(),
    };

    /// Every size a task's picker offers, buttons first.
    public static string[] SizesFor(string task) =>
        PrimarySizesFor(task).Concat(MoreSizesFor(task)).ToArray();

    public static bool ShowsSizes(string task) => SizesFor(task).Length > 0;

    public static bool IsPrimarySize(string task, string? key) =>
        PrimarySizesFor(task).Contains(Key(key));

    /// The output value a task actually sends, given whatever a saved
    /// prompt, a history tweak, a restored queue or the previous task
    /// left behind.  A size the task offers is kept as-is (Auto
    /// included, so an old Extend-on-Auto preset stays on Auto); a size
    /// the backend would refuse or ignore -- Original or a shape for a
    /// wallpaper, Original for Create, a frame for Edit or Upscale, the
    /// "upscale"/"background"/"logo" route tokens history can carry,
    /// anything unknown -- maps to the task's honest default
    /// instead of being sent silently: iPhone, Square, Original and
    /// Auto respectively.
    /// Auto keeps any catalog size and maps the rest to Auto.
    public static string OutputFor(string task, string? current)
    {
        var t = Task(task);
        var output = Key(current);
        return t switch
        {
            "wallpaper" => SizesFor(t).Contains(output) ? output : "iphone",
            "create" => SizesFor(t).Contains(output) ? output : "square",
            "edit" => "original",
            "upscale" => "auto",
            _ => AutoSizes.Contains(output) ? output : "auto",
        };
    }
}

/// WebP display decoding.  GDI+ has no WebP codec, so the invisible
/// Pillow backend (which already decodes the file for generation) returns
/// PNG bytes for the window to show.  Display only: generation always
/// sends the original WebP at full resolution, and outputs stay PNG.
public static class NativeWebP
{
    /// RIFF....WEBP magic, so a renamed file is judged by its content.
    public static bool IsWebP(byte[] bytes) =>
        bytes.Length >= 12
        && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
        && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P';

    /// POST /decode-webp body.  No bounds means the exact oriented size
    /// (mask and before/after alignment); bounds mean a thumbnail whose
    /// reply still reports the original width/height.
    public static JsonObject DecodeBody(byte[] bytes, int? maxWidth = null, int? maxHeight = null)
    {
        var body = new JsonObject { ["image_base64"] = Convert.ToBase64String(bytes) };
        if (maxWidth != null && maxHeight != null)
        {
            body["max_width"] = maxWidth;
            body["max_height"] = maxHeight;
        }
        return body;
    }
}

/// Real transparency in a decoded 32-bit BGRA picture.  GDI+ hands the
/// window 32bppArgb for opaque JPEGs too, so the pixel format alone
/// would put a checkerboard behind every photo; only an alpha byte
/// below 255 counts.  The WinForms half copies one locked row at a
/// time into a reusable buffer and stops at the first such byte, so a
/// mostly transparent logo answers immediately and even a full-size
/// opaque 7680x2160 compare is one stride scan of alpha bytes, never
/// a second copy of the picture.  Stride padding is not pixels and
/// is never read as transparency.
public static class NativeAlpha
{
    public static bool BgraRowHasTransparency(ReadOnlySpan<byte> row, int width)
    {
        int pixels = Math.Min(Math.Max(0, width), row.Length / 4);
        for (int x = 0; x < pixels; x++)
            if (row[x * 4 + 3] < 255) return true;
        return false;
    }

    public static bool BgraHasTransparency(byte[] bytes, int width, int height, int stride)
    {
        int rowBytes = Math.Abs(stride);
        if (width <= 0 || height <= 0 || rowBytes < width * 4) return false;
        for (int y = 0; y < height; y++)
        {
            int at = y * rowBytes;
            if (at >= bytes.Length) break;
            if (BgraRowHasTransparency(
                    bytes.AsSpan(at, Math.Min(rowBytes, bytes.Length - at)), width))
                return true;
        }
        return false;
    }
}

/// One missing model, named by the exact installer/Models toggle so
/// the route note can avoid repeating a backend error that already
/// names it.
public sealed record NativeMissingModel(string Toggle, string Text);

/// Missing-model guidance belongs to the job that needs the model,
/// never to startup.  the other user deliberately installed no wallpaper model
/// (2026-12-14) and a green banner about it followed him into
/// Upscale; the backend's /ui-info warnings are therefore not shown
/// as a banner at all.  This reads structured model state instead:
/// wallpaper_models from /health (installed true/false/null, engine,
/// installer_toggle, in the profile's own order) and Klein's file
/// state from /models.  Unknown (null) never nags -- the backend
/// does not lock the user out on a guess either, and its job error
/// stays the exact, file-level last word.
///
/// `engaged` is the window's one bit of history: false until panhead2016
/// picks a task or edit mode, adds an image or batch, applies a
/// saved prompt/history/queue, or presses Generate.  The default
/// task on a fresh window is not a choice he made, so it says
/// nothing about models; dropping a photo into that same default
/// task is an attempt, so it does.
public static class NativeModelGuidance
{
    public const string KleinToggle = "FLUX.2 Klein 4B Edit + Create";

    /// Klein from the files actually on disk (GET /models), because
    /// downloading it in Models does not rewrite install.json's
    /// logo_general flag and a flag-only check would keep nagging
    /// after the download.  The flag is only the fallback when the
    /// backend cannot see a ComfyUI folder at all, which is exactly
    /// when the backend's own require_klein falls back to it too.
    public static bool? KleinInstalled(JsonObject? modelPacks, bool? installedMode)
    {
        if (NativeJson.Bool(modelPacks, "available") == true
            && (NativeJson.Arr(modelPacks, "packs") ?? new JsonArray())
                .OfType<JsonObject>()
                .FirstOrDefault(p => NativeJson.Str(p, "key") == "flux2_klein_4b") is { } pack)
            return NativeJson.Bool(pack, "installed") ?? installedMode;
        return installedMode;
    }

    private static string? Toggle(JsonObject? model) =>
        NativeJson.Str(model, "installer_toggle") is { Length: > 0 } t ? t : null;

    private static bool KnownMissing(List<JsonObject> models) =>
        models.Count > 0 && models.All(m => NativeJson.Bool(m, "installed") == false);

    /// Guidance for the route the backend just decided, or -- when
    /// the route was refused for want of an image or a mask -- for
    /// the task panhead2016 picked.  A refused Auto has no known route,
    /// so it gets nothing until the backend can name one; a valid
    /// Auto route is judged by that route, extend included.
    /// Upscale and Remove background never get this: their own
    /// missing-pack errors come from the backend job, and a missing
    /// wallpaper or Klein model is not their problem.
    public static NativeMissingModel? For(string? routeKind, string? effectiveAction,
        bool engaged, bool? kleinInstalled, JsonArray? wallpaperModels,
        List<JsonObject>? editModels = null, string? pickedModelKey = null)
    {
        if (!engaged) return null;
        string kind = !string.IsNullOrWhiteSpace(routeKind)
            ? routeKind.Trim().ToLowerInvariant()
            : (effectiveAction ?? "").Trim().ToLowerInvariant();
        var models = (wallpaperModels ?? new JsonArray()).OfType<JsonObject>().ToList();
        var flux = models.Where(m => NativeJson.Str(m, "engine") != "qwen").ToList();
        switch (kind)
        {
            case "extend":
            {
                if (!KnownMissing(models)) return null;
                // The profile's own recommendation, from the data:
                // Qwen or the first Fill on 16GB, just the first
                // (light) Fill where Qwen is not offered -- never
                // the Fill quant that would spill on that card.
                var toggles = new List<string>();
                if (Toggle(models.FirstOrDefault(
                        m => NativeJson.Str(m, "engine") == "qwen")) is { } qwen)
                    toggles.Add(qwen);
                if (Toggle(flux.FirstOrDefault() ?? models.FirstOrDefault()) is { } fill
                    && !toggles.Contains(fill))
                    toggles.Add(fill);
                if (toggles.Count == 0) return null;
                string names = string.Join(" or ", toggles.Select(t => "\"" + t + "\""));
                return new NativeMissingModel(toggles[0],
                    "No wallpaper model is installed yet, so Make wallpaper cannot run. "
                    + $"Download {names} in Models, or run " + Logic.SetupFileName + " again and turn it on.");
            }
            case "mask_edit":
            {
                if (!KnownMissing(flux) || Toggle(flux[0]) is not { } toggle) return null;
                return new NativeMissingModel(toggle,
                    "Paint an area needs FLUX.1 Fill, and no FLUX Fill model is installed. "
                    + $"Download \"{toggle}\" in Models, or run " + Logic.SetupFileName + " again and turn it on. "
                    + (models.Any(m => NativeJson.Str(m, "engine") == "qwen")
                        ? "Klein and Qwen cannot do a painted mask in this app."
                        : "Klein cannot do a painted mask in this app."));
            }
            case "create" or "edit" or "logo":
            {
                // The backend route is authoritative here: it already
                // refused a missing explicit model by name, and a
                // Qwen run must never be nagged about missing Klein.
                // With rows in hand, only the picked row can speak;
                // without them (nothing answered yet) the old Klein
                // sentence is all that is known.
                string what = kind switch
                {
                    "logo" => "Cut out a logo",
                    "create" => "Create",
                    _ => "Edit",
                };
                if (editModels != null)
                {
                    var row = NativeEditModel.Row(editModels, pickedModelKey);
                    if (row == null
                        || NativeJson.Bool(row, "installed") != false)
                        return null;
                    string pack = NativeJson.Str(row, "pack_label")
                        ?? NativeJson.Str(row, "installer_toggle") ?? KleinToggle;
                    return new NativeMissingModel(pack,
                        $"\"{NativeJson.Str(row, "label") ?? "That model"}\" is not installed, so {what} cannot run with it yet. "
                        + $"Download \"{pack}\" in Models, or run " + Logic.SetupFileName
                        + " again and turn it on. PanGen will not quietly use another model.");
                }
                return kleinInstalled == false
                    ? new NativeMissingModel(KleinToggle,
                        $"\"{KleinToggle}\" is not installed, so {what} cannot run yet. "
                        + "Download it in Models, or run " + Logic.SetupFileName + " again and turn it on.")
                    : null;
            }
            default:
                return null;
        }
    }

    /// The route note plus the guidance, once.  A backend route
    /// error that already names the exact toggle is the better
    /// message (it can name missing files), so nothing is added
    /// over it.
    public static string Append(string note, NativeMissingModel? missing) =>
        missing == null || note.Contains(missing.Toggle, StringComparison.Ordinal)
            ? note
            : note == "" ? missing.Text : note + "\r\n\r\n" + missing.Text;
}

public enum NativeBackendAction { Current, WaitForJobs, Restart }

/// The backend version handshake.  Closing PanGen stops its own
/// processes now, but a crash, a killed window or an older PanGen
/// can still leave a backend on the port, and that backend silently
/// predating a feature is how "ultrawide7680" became an unknown
/// upscale size (panhead2016, 2026-12-14).  The backend reports
/// backend_build -- the SHA-256 of app\wallpaper_app.py as it was
/// when it started -- in /health and /ui-info, with active_jobs
/// and pid; the exe hashes the file on disk and compares.  No
/// build at all means a backend from before the handshake.
public static class NativeBackendBuild
{
    public static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static bool Matches(string? disk, string? running) =>
        !string.IsNullOrWhiteSpace(disk) && !string.IsNullOrWhiteSpace(running)
        && string.Equals(disk.Trim(), running.Trim(), StringComparison.OrdinalIgnoreCase);

    /// A matching backend is kept, jobs and all.  A missing or
    /// different build with known work running waits for that work;
    /// with no work -- or no active_jobs field to ask, which only a
    /// pre-handshake backend lacks -- it restarts.  That last case
    /// is a judgement, stated plainly: the PanGen window is closed
    /// (the single-instance mutex says so), a batch cannot advance
    /// without it, and the queue, finished files and partial
    /// downloads all resume, so keeping a backend that cannot even
    /// name its own version would only bring the stale-feature bug
    /// back.  One in-flight job from that old session can be stopped
    /// by the restart; nothing finished is lost.
    public static NativeBackendAction Decide(string? disk, string? running, int? activeJobs) =>
        Matches(disk, running) ? NativeBackendAction.Current
        : activeJobs is > 0 ? NativeBackendAction.WaitForJobs
        : NativeBackendAction.Restart;
}

/// What Windows can tell the exe about a listening process.
public sealed record NativeProcessIdentity(
    int Pid, string? Name, string? ExePath, string? CommandLine);

/// Which Python processes are PanGen's to stop.  panhead2016 asked for
/// Stop PanGen to just happen on close (2026-12-14), and stop.ps1
/// blindly kills whoever owns 8765 and 8188; the exe must do
/// better, because a ComfyUI or Python he or the other user started elsewhere
/// is not PanGen's to kill.  Proof is one of:
///
///   * the PID this launch started itself (the caller also checks
///     the process start time, so a recycled PID cannot match), or
///   * a Python command line naming this install folder's own
///     script: app\wallpaper_app.py for the backend, a ComfyUI
///     main.py under the folder for ComfyUI -- plus the older
///     relative "main.py --port 8188" launch, only when the Python
///     executable itself is in the install folder.
///
/// Anything else -- no command line, another folder, another
/// program on the port -- is unproven and is left running, logged
/// plainly.  Paths are compared lexically as Windows paths, so
/// this stays testable on Linux and a ".." cannot walk a script
/// out of the folder and still match.
public static class NativeProcessOwnership
{
    /// A Windows path in one canonical spelling, or null when it is
    /// not an absolute Windows path at all.  Forward slashes, the
    /// \\?\ prefix, "." and ".." and a trailing slash all settle;
    /// case is kept and compared without regard to it.
    public static string? NormalizeWindowsPath(string? path)
    {
        string p = (path ?? "").Trim().Trim('"').Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        string head;
        string rest;
        if (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '\\')
        { head = p[..2]; rest = p[3..]; }
        else if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = p[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return null;
            head = @"\\" + parts[0] + "\\" + parts[1];
            rest = string.Join("\\", parts.Skip(2));
        }
        else return null;
        var segments = new List<string>();
        foreach (var segment in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return segments.Count == 0 ? head : head + "\\" + string.Join("\\", segments);
    }

    public static bool IsUnder(string? path, string? root)
    {
        string? p = NormalizeWindowsPath(path), r = NormalizeWindowsPath(root);
        return p != null && r != null
            && (p.Equals(r, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static bool Same(string? a, string? b) =>
        NormalizeWindowsPath(a) is { } x && NormalizeWindowsPath(b) is { } y
        && x.Equals(y, StringComparison.OrdinalIgnoreCase);

    public static bool IsPython(string? name)
    {
        string n = (name ?? "").Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n.Equals("python", StringComparison.OrdinalIgnoreCase)
            || n.Equals("pythonw", StringComparison.OrdinalIgnoreCase)
            || n.Equals("python3", StringComparison.OrdinalIgnoreCase);
    }

    /// Command-line words, quotes honoured, so an install folder
    /// with spaces is one script path and not three fragments.
    public static List<string> Tokens(string? commandLine)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false, started = false;
        string s = commandLine ?? "";
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length && s[i + 1] == '"')
            { current.Append('"'); started = true; i++; continue; }
            if (c == '"') { quoted = !quoted; started = true; continue; }
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (started) { tokens.Add(current.ToString()); current.Clear(); started = false; }
                continue;
            }
            current.Append(c); started = true;
        }
        if (started) tokens.Add(current.ToString());
        return tokens;
    }

    private static bool Tracked(NativeProcessIdentity p, int? trackedPid) =>
        trackedPid is { } pid && pid > 0 && p.Pid == pid && IsPython(p.Name);

    public static bool IsBackend(NativeProcessIdentity p, string root, int? trackedPid = null)
    {
        if (Tracked(p, trackedPid)) return true;
        if (!IsPython(p.Name) || NormalizeWindowsPath(root) is not { } r) return false;
        return Tokens(p.CommandLine).Skip(1)
            .Any(t => Same(t, r + @"\app\wallpaper_app.py"));
    }

    public static bool IsComfy(NativeProcessIdentity p, string root, int? trackedPid = null)
    {
        if (Tracked(p, trackedPid)) return true;
        if (!IsPython(p.Name) || NormalizeWindowsPath(root) is not { } r) return false;
        var tokens = Tokens(p.CommandLine);
        bool port = tokens.Any(t => t.Equals("--port=8188", StringComparison.OrdinalIgnoreCase))
            || tokens.Zip(tokens.Skip(1), (a, b) => (a, b))
                     .Any(x => x.a.Equals("--port", StringComparison.OrdinalIgnoreCase)
                               && x.b == "8188");
        if (!port) return false;
        foreach (var token in tokens.Skip(1))
        {
            if (NormalizeWindowsPath(token) is { } script
                && IsUnder(script, r)
                && script.EndsWith(@"\ComfyUI\main.py", StringComparison.OrdinalIgnoreCase))
                return true;
            // The launch before the script path was made absolute:
            // the install folder's own Python, main.py by relative
            // name, PanGen's ComfyUI port.  A relative main.py from
            // a Python elsewhere proves nothing.
            if ((token.Equals("main.py", StringComparison.OrdinalIgnoreCase)
                    || token.Equals(@".\main.py", StringComparison.OrdinalIgnoreCase))
                && IsUnder(p.ExePath, r))
                return true;
        }
        return false;
    }
}

/// Preset / create-plan size truth, from GET /ui-info
/// ({ok, profile, profile_note, warnings/install_warnings,
/// installed_modes, wallpaper_models, default_wallpaper_model,
/// preset_info, create_plans} -- _ui_preset_info / _ui_create_plans
/// verbatim).  The mirrored constants below are only the fallback for an
/// older backend still running without that endpoint; they were verified
/// equal to Python for both profiles on 2026-12-14, but if Python sizes
/// change, only /ui-info keeps the labels honest.
public sealed class NativeUiInfo
{
    public string Profile { get; set; } = "16gb";
    public string? ProfileNote { get; set; }
    public List<string> Warnings { get; set; } = new();
    // preset key -> {label, final:[w,h], anchor, flux:{standard|safe:{key,label,generation}}, qwen:{standard,safe}|null}
    public JsonObject Presets { get; set; } = new();
    // output key -> {standard|safe:{kind,native,final}}
    public JsonObject CreatePlans { get; set; } = new();
    public bool FromServer { get; set; }
    public List<JsonObject> EditModels { get; set; } = new();

    public static NativeUiInfo? FromJson(JsonObject? o)
    {
        if (o == null) return null;
        var presets = NativeJson.Obj(o, "preset_info") ?? NativeJson.Obj(o, "presets");
        var plans = NativeJson.Obj(o, "create_plans");
        if (presets == null || plans == null) return null;
        var info = new NativeUiInfo
        {
            Profile = NativeJson.Str(o, "profile") ?? "16gb",
            ProfileNote = NativeJson.Str(o, "profile_note"),
            Presets = presets, CreatePlans = plans, FromServer = true,
            EditModels = NativeEditModel.Rows(o),
        };
        if (NativeJson.Arr(o, "warnings") is { } w)
            info.Warnings = w.OfType<JsonValue>()
                .Select(v => v.TryGetValue<string>(out var s) ? s : null)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        return info;
    }

    private static JsonArray Sz(int w, int h) => new(w, h);
    private static JsonObject Mode(string key, int w, int h) =>
        new() { ["key"] = key, ["generation"] = Sz(w, h) };

    public static NativeUiInfo Mirrored(string profile)
    {
        // Unknown never mirrors 16GB (that labelled 16GB tables as 12gb).
        string prof = profile is "16gb" or "12gb" ? profile : "8gb";
        bool gb16 = prof == "16gb";
        var finals = new Dictionary<string, (int, int)>
        {
            ["iphone"] = (1320, 2860), ["ipad"] = (1320, 1760),
            ["ultrawide"] = (3754, 1056), ["mac"] = (3024, 1964),
            ["3840"] = (3840, 2160), ["2560"] = (2560, 1440), ["1920"] = (1920, 1080),
        };
        // (standard, safe) FLUX Fill native generation per preset.
        var flux16 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((1328, 2864), (960, 2080)), ["ipad"] = ((1328, 1760), (1008, 1344)),
            ["ultrawide"] = ((3760, 1056), (2560, 720)), ["mac"] = ((3024, 1968), (1760, 1152)),
            ["3840"] = ((3840, 2160), (1920, 1088)), ["2560"] = ((2560, 1440), (1792, 1008)),
            ["1920"] = ((1920, 1088), (1280, 720)),
        };
        var flux8 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((768, 1664), (576, 1248)), ["ipad"] = ((960, 1280), (768, 1024)),
            ["ultrawide"] = ((2048, 576), (1536, 432)), ["mac"] = ((1360, 880), (1056, 688)),
            ["3840"] = ((1456, 816), (1136, 640)), ["2560"] = ((1456, 816), (1136, 640)),
            ["1920"] = ((1456, 816), (1136, 640)),
        };
        var flux12 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((896, 1952), (768, 1664)), ["ipad"] = ((1152, 1536), (960, 1280)),
            ["ultrawide"] = ((2496, 704), (2048, 576)), ["mac"] = ((1632, 1056), (1360, 880)),
            ["3840"] = ((1760, 992), (1456, 816)), ["2560"] = ((1760, 992), (1456, 816)),
            ["1920"] = ((1760, 992), (1456, 816)),
        };
        var qwen = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((896, 1952), (672, 1472)), ["ipad"] = ((1152, 1536), (864, 1152)),
            ["ultrawide"] = ((2496, 704), (1920, 544)), ["mac"] = ((1632, 1056), (1248, 800)),
            ["3840"] = ((1760, 992), (1312, 736)), ["2560"] = ((1760, 992), (1312, 736)),
            ["1920"] = ((1760, 992), (1312, 736)),
        };
        var labels = new Dictionary<string, string>
        {
            ["iphone"] = "iPhone", ["ipad"] = "iPad", ["ultrawide"] = "Ultrawide",
            ["mac"] = "Mac", ["3840"] = "3840x2160", ["2560"] = "2560x1440", ["1920"] = "1920x1080",
        };
        var presets = new JsonObject();
        foreach (var key in NativeCatalog.FixedOutputs)
        {
            var f = (prof == "16gb" ? flux16 : prof == "12gb" ? flux12 : flux8)[key];
            presets[key] = new JsonObject
            {
                ["label"] = labels[key],
                ["final"] = Sz(finals[key].Item1, finals[key].Item2),
                ["anchor"] = key is "iphone" or "ipad" ? "bottom" : "center",
                ["flux"] = new JsonObject
                {
                    ["standard"] = Mode(gb16 ? "full" : "standard", f.Item1.Item1, f.Item1.Item2),
                    ["safe"] = Mode("safe", f.Item2.Item1, f.Item2.Item2),
                },
                ["qwen"] = gb16
                    ? new JsonObject
                    {
                        ["standard"] = Sz(qwen[key].Item1.Item1, qwen[key].Item1.Item2),
                        ["safe"] = Sz(qwen[key].Item2.Item1, qwen[key].Item2.Item2),
                    }
                    : null,
                // v1 generates on the roughly 1 MP safe canvas in
                // both modes; /ui-info is the truth when it answers.
                ["qwen_v1"] = gb16
                    ? new JsonObject
                    {
                        ["standard"] = Sz(qwen[key].Item2.Item1, qwen[key].Item2.Item2),
                        ["safe"] = Sz(qwen[key].Item2.Item1, qwen[key].Item2.Item2),
                    }
                    : null,
            };
        }

        var createFixed16 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((960, 2080), (704, 1520)), ["ipad"] = ((1232, 1648), (864, 1152)),
            ["ultrawide"] = ((2560, 720), (1536, 432)), ["mac"] = ((1744, 1136), (1232, 800)),
            ["3840"] = ((1920, 1088), (1280, 720)), ["2560"] = ((1920, 1088), (1280, 720)),
            ["1920"] = ((1920, 1088), (1280, 720)),
        };
        var createFixed8 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((704, 1520), (544, 1184)), ["ipad"] = ((864, 1152), (672, 896)),
            ["ultrawide"] = ((1536, 432), (1152, 320)), ["mac"] = ((1232, 800), (960, 624)),
            ["3840"] = ((1280, 720), (1024, 576)), ["2560"] = ((1280, 720), (1024, 576)),
            ["1920"] = ((1280, 720), (1024, 576)),
        };
        var createFixed12 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["iphone"] = ((832, 1808), (704, 1520)), ["ipad"] = ((1072, 1424), (864, 1152)),
            ["ultrawide"] = ((2272, 640), (1536, 432)), ["mac"] = ((1552, 1008), (1232, 800)),
            ["3840"] = ((1632, 912), (1280, 720)), ["2560"] = ((1632, 912), (1280, 720)),
            ["1920"] = ((1632, 912), (1280, 720)),
        };
        var shapes12 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["square"] = ((1248, 1248), (1024, 1024)), ["landscape"] = ((1632, 912), (1280, 720)),
            ["portrait"] = ((1008, 1472), (832, 1216)),
        };
        var shapes16 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["square"] = ((1440, 1440), (1024, 1024)), ["landscape"] = ((1920, 1088), (1280, 720)),
            ["portrait"] = ((1088, 1568), (832, 1216)),
        };
        var shapes8 = new Dictionary<string, ((int, int), (int, int))>
        {
            ["square"] = ((1024, 1024), (768, 768)), ["landscape"] = ((1280, 720), (1024, 576)),
            ["portrait"] = ((832, 1216), (640, 928)),
        };
        var plans = new JsonObject();
        void Plan(string key, string kind, ((int, int), (int, int)) sizes, (int, int)? final)
        {
            JsonObject One((int, int) native) => new()
            {
                ["kind"] = kind,
                ["native"] = Sz(native.Item1, native.Item2),
                ["final"] = Sz((final ?? native).Item1, (final ?? native).Item2),
            };
            plans[key] = new JsonObject { ["standard"] = One(sizes.Item1), ["safe"] = One(sizes.Item2) };
        }
        foreach (var key in NativeCatalog.FixedOutputs)
            Plan(key, "fixed", (prof == "16gb" ? createFixed16 : prof == "12gb" ? createFixed12 : createFixed8)[key], finals[key]);
        foreach (var key in NativeCatalog.ShapeOutputs)
            Plan(key, "shape", (prof == "16gb" ? shapes16 : prof == "12gb" ? shapes12 : shapes8)[key], null);

        return new NativeUiInfo
        {
            Profile = prof,
            Presets = presets, CreatePlans = plans, FromServer = false,
            ProfileNote = prof == "12gb"
                ? "12GB profile: Klein's text encoder runs on CPU, edits generate at about 1 MP (Safe 0.6 MP), and Create generates bigger than 8GB (1248 square, 1632x912 landscape) with tiled VAE and no --lowvram. Optional Qwen Edit (17.29 GB, unticked) does smarter Edit, Cut out a logo and Create at about 1 MP, slow and not yet run in PanGen on a real 3060; no Qwen wallpaper. Extend is FLUX.1 Fill Q3_K_S (Q6_K at 9.86 GB would spill on 12GB) with CPU text encoders and tiled VAE: iPhone 896x1952, iPad 1152x1536, ultrawide 2496x704, Mac 1632x1056, 16:9 frames 1760x992, all native. This is NOT full-res generation; the real photo is still composited back at final size. Untested on a real 3060 12GB yet."
                : gb16
                ? "16GB+ profile: Qwen Extend generates the whole scene at about 1.75 MP a stage (Safe about 1 MP), staging automatically when a frame is too extreme for one pass. FLUX Fill Standard is full/working resolution built strip by strip — iPhone 1328x2864, iPad 1328x1760, ultrawide 3760x1056, Mac 3024x1968, 3840x2160, 2560x1440, 1920x1088 — and can be very slow. Direct 7680x2160 generation is never claimed. Edit and Cut out a logo default to the same Qwen pack when installed (no new download), with Klein (fast) beside it."
                : "8GB profile: Klein is the edit model (Qwen is not offered: its text encoder alone is 9.35 GB); Klein's text encoder runs on CPU and edits generate at about 1 MP (Safe 0.6 MP), so expect slower runs and keep system RAM free. Extend is FLUX.1 Fill Q3_K_S with CPU text encoders and tiled VAE: iPhone 768x1664, iPad 960x1280, ultrawide 2048x576, Mac 1360x880, 16:9 frames 1456x816, all native. This is NOT full-res generation; the real photo is still composited back at final size.",
        };
    }
}

public static class NativePayload
{
    /// The tool knobs a route or job body carries.  Cut out a logo is
    /// the one shape that differs, and on purpose: it sends
    /// trim_logo and no background_method at all, because which
    /// background removal runs after stage 1 is the backend's call,
    /// not a picker the dad never saw.  Every other action sends
    /// exactly what it always sent.
    public static JsonObject ToolParams(NativeSettings s, string? action = null)
    {
        var body = new JsonObject
        {
            ["mask_feather"] = s.MaskFeather,
            ["upscale_scale"] = s.UpscaleScale,
            ["upscale_width"] = s.UpscaleWidth,
            ["upscale_model"] = s.UpscaleModel,
        };
        if ((action ?? s.Action) == "logo") body["trim_logo"] = s.TrimLogo;
        else body["background_method"] = s.BackgroundMethod;
        return body;
    }

    private static JsonObject Merge(JsonObject into, JsonObject from)
    {
        foreach (var (k, v) in from) into[k] = v?.DeepClone();
        return into;
    }

    /// POST /route body, exactly as the page sent it.
    public static JsonObject RouteBody(NativeSettings s, string prompt, bool hasImage,
        bool hasMask, bool batch, (int W, int H)? inputSize,
        string? sourceResultId = null)
    {
        var body = new JsonObject
        {
            ["has_image"] = hasImage,
            ["action"] = s.Action,
            ["output"] = s.Output,
            ["prompt"] = prompt,
            ["has_mask"] = hasMask,
            ["batch"] = batch,
            // The backend resolver needs the picks and the size mode
            // to answer with the exact plan; null stays dynamic.
            ["resolution"] = s.Resolution,
            ["edit_model"] = s.EditModel,
            ["logo_model"] = s.LogoModel,
            ["create_model"] = s.CreateModel,
        };
        Merge(body, ToolParams(s));
        body["input_size"] = inputSize is { } d ? new JsonArray(d.W, d.H) : null;
        if (sourceResultId != null) body["source_result_id"] = sourceResultId;
        return body;
    }

    /// The shared half of a /unified body.  steps is omitted entirely when
    /// blank (auto), never sent as null -- the workers test presence.
    /// A Cut out a logo job also settles the knobs that do not apply to
    /// it before anything is sent: the best-effort transparent
    /// companion (the final PNG already is the transparent one), the
    /// 7680 Extend resize and also-make frames are off in the body and
    /// in the nested settings copy alike, and no background_method
    /// rides along in either.  The window's own checkboxes keep
    /// whatever panhead2016 picked for the tasks they do apply to.
    public static JsonObject CommonBody(NativeSettings s, string prompt, string? action = null)
    {
        bool logo = (action ?? s.Action) == "logo";
        var sent = s.Clone();
        if (logo)
        {
            sent.Transparent = false;
            sent.Ultrawide7680 = false;
            sent.AlsoMake = new List<string>();
        }
        var body = new JsonObject
        {
            ["prompt"] = prompt,
            ["resolution"] = sent.Resolution,
            ["model"] = string.IsNullOrEmpty(sent.Model) ? null : sent.Model,
            ["edit_model"] = sent.EditModel,
            ["logo_model"] = sent.LogoModel,
            ["create_model"] = sent.CreateModel,
            ["attempts"] = sent.Attempts,
            ["seed"] = sent.Seed,
            ["guidance"] = sent.Guidance,
            ["transparent"] = sent.Transparent,
            ["ultrawide_7680"] = sent.Ultrawide7680,
            ["auto_fallback"] = sent.AutoFallback,
            ["placement"] = sent.Placement,
            ["placement_offset"] = sent.PlacementOffset,
            ["engine"] = sent.Engine,
        };
        Merge(body, ToolParams(sent, action));
        var settings = sent.ToJson();
        if (logo) settings.Remove("background_method");
        body["settings"] = settings;
        if (sent.Steps is { } steps) body["steps"] = steps;
        return body;
    }

    /// One /unified job.  image_base64 / mask_base64 are bare base64 (no
    /// data: prefix); the mask is a white-on-black PNG, white = edit.
    public static JsonObject JobBody(NativeSettings s, string prompt, string action,
        bool batch, string output, string? imageBase64, string? maskBase64,
        string? sourceName, (int W, int H)? inputSize, long? seedOverride = null,
        bool seedOverridden = false, string? sourceResultId = null)
    {
        var body = CommonBody(s, prompt, action);
        if (seedOverridden) body["seed"] = seedOverride;
        body["action"] = action;
        body["batch"] = batch;
        body["output"] = output;
        body["image_base64"] = imageBase64;
        if (!batch) body["mask_base64"] = maskBase64;
        body["source_name"] = sourceName;
        body["input_size"] = inputSize is { } d ? new JsonArray(d.W, d.H) : null;
        if (sourceResultId != null) body["source_result_id"] = sourceResultId;
        return body;
    }

    /// Queue identity of a tool run, so "already done" means done at these
    /// exact tool settings, not just done once.
    public static string ToolOutputToken(NativeSettings s) => s.Action switch
    {
        "upscale" => "upscale-" + s.UpscaleScale
            + (s.UpscaleScale == "custom" ? "-" + (s.UpscaleWidth?.ToString(CultureInfo.InvariantCulture) ?? "?") : "")
            + "-" + s.UpscaleModel,
        "background" => "background-" + s.BackgroundMethod,
        // Model and trimming both change the file a queue owes.
        // Klein keeps its exact pre-1.6 tokens, so an old queue is
        // still recognised as the Klein queue it was; Qwen gets its
        // own, never "already done" on Klein's work.
        "logo" => s.LogoModel == NativeEditModel.Qwen
            ? (s.TrimLogo ? "logo-qwen-trimmed" : "logo-qwen-untrimmed")
            : (s.TrimLogo ? "logo-trimmed" : "logo-untrimmed"),
        var a => NativeCatalog.ToolActions.Contains(a) ? a : "original",
    };

    /// The one-click trio (2.0.3): iPhone is the size, iPad and
    /// Ultrawide ride in Also make, Mac stays out.  The composer
    /// button writes exactly this onto the Size picker and the
    /// Also make checks before it presses Generate, so what the
    /// composer shows is what runs: three sizes per photo, and
    /// BatchOutputs below expands them to exactly those three.
    public const string TrioPrimary = "iphone";
    public static readonly string[] TrioAlsoMake = { "ipad", "ultrawide" };

    /// Outputs one batch photo owes, given the server's route.
    public static List<string> BatchOutputs(string routeKind, string? preset, NativeSettings s)
    {
        if (routeKind == "extend" && preset != null)
        {
            var list = new List<string> { preset };
            list.AddRange(s.AlsoMake.Where(x => x != preset && NativeCatalog.FixedOutputs.Contains(x)));
            return list;
        }
        if (routeKind == "edit")
            return new List<string> { s.EditModel == NativeEditModel.Qwen
                ? "qwen-edit" : "original" };
        var tool = s.Clone(); tool.Action = routeKind;
        return new List<string> { ToolOutputToken(tool) };
    }

    /// The output value a batch job sends for one owed token.  Just
    /// the logo sends the same "original" its route body and single
    /// job send; "logo" is the token the backend answers with, never
    /// a size this window asks for.
    public static string BatchJobOutput(string routeKind, string token) =>
        routeKind is "edit" or "logo" ? "original" : routeKind == "extend" ? token : "auto";
}

public static class NativeText
{
    /// One prompt, whitespace collapsed and capped for a heading or
    /// a card line -- never the full multi-line prompt in a label.
    public static string ShortPrompt(string prompt)
    {
        string clean = string.Join(" ", prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= 96 ? clean : clean[..93].TrimEnd() + "…";
    }

    public static string Duration(double? seconds)
    {
        if (seconds == null) return "—";
        var s = Math.Max(0, (long)Math.Round(seconds.Value));
        long h = s / 3600, m = s % 3600 / 60, x = s % 60;
        return h > 0 ? $"{h}h {m}m" : m > 0 ? $"{m}m {x:00}s" : $"{x}s";
    }

    public static string Bytes(long? n)
    {
        if (n == null) return "—";
        return n >= 1_000_000_000 ? (n.Value / 1e9).ToString("0.00", CultureInfo.InvariantCulture) + " GB"
            : n >= 1_000_000 ? Math.Round(n.Value / 1e6) + " MB"
            : Math.Round(n.Value / 1e3) + " KB";
    }

    /// (headline, detail) for a job's ProgressTracker snapshot.  Real
    /// sampler steps when the backend has them; phase + elapsed, never an
    /// invented percent, when it does not.
    public static (string Headline, string Detail, double? Percent, bool Indeterminate)
        Progress(JsonObject? job)
    {
        var q = NativeJson.Obj(job, "progress");
        var status = NativeJson.Str(job, "status") ?? "";
        // Terminal is terminal (1.4): the last poll of a failed job
        // used to render its running snapshot unchanged, so an
        // indeterminate stripe kept its 60ms timer forever and a
        // sampler bar kept promising an ETA.  No terminal status may
        // animate, count down or wait, whatever the snapshot says.
        bool terminal = status is "done" or "error" or "cancelled" or "stopped";
        string terminalHeadline = status switch
        {
            "error" => "Failed", "cancelled" => "Cancelled",
            "stopped" => "Stopped", _ => "Finished",
        };
        if (q == null)
            return terminal
                ? (terminalHeadline, status == "done" ? "Finished" : "Stopped", null, false)
                : ("Working…", NativeJson.Str(job, "message") ?? "", null, true);
        bool indeterminate = NativeJson.Bool(q, "indeterminate") == true;
        string phase = NativeJson.Str(q, "phase") ?? "";
        // The phases a sampler can still be on its way in.  Anything
        // else -- Cut out a logo's background removal, a BiRefNet run
        // -- has no sampler steps coming, however many the finished
        // stage had.
        bool sampling = phase is "" or "starting" or "planned" or "generating";
        var percent = NativeJson.Double(q, "percent");
        var headline = terminal && status != "done" ? terminalHeadline
            : indeterminate && !terminal ? "Working…"
            : percent == null ? terminal ? terminalHeadline : "Planning…"
            : percent.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        var bits = new List<string>
        {
            "Elapsed " + Duration(NativeJson.Double(q, "elapsed_seconds")),
            status == "done" ? "Finished"
                : terminal ? "Stopped"
                : indeterminate ? "No sampler steps to count — elapsed only, no invented percent"
                : NativeJson.Double(q, "eta_seconds") == null ? "ETA after a few real sampler steps"
                : "About " + Duration(NativeJson.Double(q, "eta_seconds")) + " left",
            indeterminate
                ? "Phase " + phase
                : $"Candidate {NativeJson.Int(q, "candidate")} of {NativeJson.Int(q, "candidates")}",
        };
        // A stage with no sampler steps to count (Cut out a logo's
        // background removal, say) still belongs to one candidate
        // of several, and the phase alone never said which.
        if (indeterminate && NativeJson.Int(q, "candidates") is { } many and > 1)
            bits.Add($"Candidate {NativeJson.Int(q, "candidate")} of {many}");
        if (NativeJson.Int(q, "passes_total") is { } passes and > 0 && !indeterminate)
            bits.Add($"Pass {Math.Max(NativeJson.Int(q, "pass_current") ?? 0, 0)} of {passes}"
                + ((NativeJson.Int(q, "candidates") ?? 1) > 1
                    ? $" ({NativeJson.Int(q, "passes_completed")} of {NativeJson.Int(q, "passes_overall")} passes overall)" : ""));
        int? stage = NativeJson.Int(q, "stage_current") ?? NativeJson.Int(q, "stage");
        int? stages = NativeJson.Int(q, "stage_total") ?? NativeJson.Int(q, "stages_total") ?? NativeJson.Int(q, "stages");
        if (stage is { } st && stages is { } all and > 1)
            bits.Add($"Stage {Math.Clamp(st, 1, all)} of {all}");
        if (!indeterminate && !sampling && phase != "done")
            bits.Add("Phase " + phase);
        if (NativeJson.Int(q, "step") is { } step && NativeJson.Int(q, "steps") is { } steps and > 0)
            bits.Add($"Sampler step {step} of {steps}");
        else if (!terminal && sampling && NativeJson.Int(q, "steps") is { } per and > 0
                 && NativeJson.Str(q, "progress_feed") != "unavailable")
            bits.Add($"Waiting for sampler steps ({per} per pass)");
        if (!terminal && NativeJson.Str(q, "progress_feed") == "unavailable")
            bits.Add("Live step feed unavailable"
                + (NativeJson.Str(q, "progress_error") is { } e ? ": " + e : "")
                + " — the bar moves per pass instead.");
        return (headline, string.Join("  ·  ", bits.Where(b => b.Trim() != "")),
            indeterminate ? null : percent,
            !terminal && (indeterminate || percent == null));
    }

    /// Native-vs-final line under the route note.  models is /health's
    /// wallpaper_models; chosenKey the picker's value.
    public static string SizeDetail(JsonObject? route, NativeSettings s, NativeUiInfo info,
        JsonArray? models, (int W, int H)? input, int batchCount)
    {
        if (route == null) return "";
        var kind = NativeJson.Str(route, "route") ?? "";
        var res = s.Resolution == "safe" ? "safe" : "standard";
        var bits = new List<string>();
        JsonObject? Model(string? key) => models?.OfType<JsonObject>()
            .FirstOrDefault(m => NativeJson.Str(m, "key") == key);
        var chosen = Model(s.Model);
        // Whole image and Cut out a logo read the backend's own
        // edit_plan whole -- model, budget, native estimate, grid
        // and fixed steps -- so this window mirrors no geometry at
        // all.  A route with no plan can only be an older backend,
        // whose edit model was Klein at these exact sizes.
        (bool Qwen, string Native, string Size, int Steps) EditPlan()
        {
            if (NativeJson.Obj(route, "edit_plan") is { } plan)
            {
                bool qwen = NativeJson.Str(plan, "model_key") == NativeEditModel.Qwen;
                double mp = NativeJson.Double(plan, "megapixels") ?? 1.0;
                string mpText = mp.ToString(qwen ? "0.##" : "0.#",
                    CultureInfo.InvariantCulture);
                string native = plan["native_estimate"] is JsonArray
                    ? NativeJson.SizeText(plan["native_estimate"])
                    : mpText + " MP each";
                string size = (qwen && NativeJson.Int(plan, "resolution") is { } budget
                        ? budget + " budget, " : "")
                    + mpText + " MP, " + (NativeJson.Int(plan, "grid") ?? 16) + "px grid";
                return (qwen, native, size, NativeJson.Int(plan, "steps") ?? 4);
            }
            double old = res == "safe" ? 0.6 : 1.0;
            string oldNative = old.ToString("0.#", CultureInfo.InvariantCulture) + " MP each";
            if (input is { } d)
            {
                var scale = Math.Sqrt(old * 1e6 / ((double)d.W * d.H));
                int R(int v) => Math.Max(16, (int)Math.Round(v * scale / 16.0) * 16);
                oldNative = $"{R(d.W)}x{R(d.H)}";
            }
            return (false, oldNative,
                old.ToString("0.#", CultureInfo.InvariantCulture) + " MP, 16px grid", 4);
        }
        // Create likewise reads the route's own create_plan whole
        // when the backend sent one -- native and final sizes and
        // the fixed steps are that plan's, whichever model it names.
        // No plan can only be an older backend, whose Create was
        // Klein at the mirrored create-plan sizes; a Qwen pick with
        // no plan must not borrow those Klein numbers.
        (bool Qwen, string? Text, int? Steps) CreatePlan()
        {
            var plan = NativeJson.Obj(route, "create_plan");
            string? modelKey = NativeJson.Str(plan, "model_key")
                ?? NativeJson.Str(route, "create_model_key") ?? s.CreateModel;
            bool qwen = modelKey == NativeEditModel.Qwen;
            int? steps = NativeJson.Int(plan, "steps") ?? (qwen ? null : 4);
            if (plan != null)
            {
                var native = plan["native"] ?? plan["native_estimate"]
                    ?? plan["generation"];
                var final = plan["final"] ?? plan["final_estimate"]
                    ?? plan["final_size"] ?? plan["output_size"];
                string stepText = steps is { } n ? $" · {n} steps" : "";
                if (NativeJson.Size(native) != null)
                    return (qwen,
                        $"Native generation {NativeJson.SizeText(native)}"
                        + (NativeJson.Size(final) != null
                            ? $" · final file {NativeJson.SizeText(final)}"
                              + (NativeJson.Str(plan, "kind") == "fixed"
                                  ? " (Lanczos sizing, not an AI upscale)" : "")
                            : "")
                        + stepText, steps);
                if (NativeJson.Double(plan, "megapixels") is { } mp)
                {
                    string mpText = mp.ToString(qwen ? "0.##" : "0.#",
                        CultureInfo.InvariantCulture);
                    string size = (qwen && NativeJson.Int(plan, "resolution") is { } budget
                            ? budget + " budget, " : "")
                        + mpText + " MP, " + (NativeJson.Int(plan, "grid") ?? 16)
                        + "px grid";
                    return (qwen,
                        (qwen ? "Qwen native" : "Native")
                        + $" about {mpText} MP ({size})" + stepText, steps);
                }
                return (qwen, null, steps);
            }
            if (qwen)
                return (true,
                    "Qwen Create — its native size comes from the backend plan.",
                    steps);
            var mirrored = NativeJson.Obj(
                NativeJson.Obj(info.CreatePlans, NativeJson.Str(route, "output") ?? ""), res);
            return (false, mirrored == null ? null
                : $"Native generation {NativeJson.SizeText(mirrored["native"])} · final file {NativeJson.SizeText(mirrored["final"])}"
                  + (NativeJson.Str(mirrored, "kind") == "fixed"
                      ? " (Lanczos sizing, not an AI upscale)" : "")
                  + " · 4 steps", steps);
        }

        switch (kind)
        {
            case "edit":
            {
                var (qwen, native, size, steps) = EditPlan();
                bits.Add((qwen ? "Qwen native" : "Native")
                    + $" about {native} ({size}) · final file "
                    + (batchCount > 0 ? "each original size" : input is { } i ? $"{i.W}x{i.H}" : "original")
                    + $" exact · {steps} steps");
                break;
            }
            case "logo":
            {
                var (qwen, native, size, steps) = EditPlan();
                // A trimmed final size is the logo's own, so it is
                // only known once the background is gone; promising
                // the original size here would be the one number on
                // screen that was wrong.
                string final = s.TrimLogo
                    ? "transparent PNG, empty margins trimmed (final size on the result)"
                    : "transparent PNG "
                      + (batchCount > 0 ? "each original size" : input is { } i ? $"{i.W}x{i.H}" : "original")
                      + " exact, margins kept";
                bits.Add((qwen ? "Qwen" : "FLUX.2 Klein")
                    + $" native about {native} ({size}) · {steps} steps, then background removal · {final} · opaque "
                    + (qwen ? "Qwen" : "Klein") + " intermediate kept");
                break;
            }
            case "create":
            {
                if (CreatePlan().Text is { } text) bits.Add(text);
                break;
            }
            case "mask_edit":
            {
                var m = chosen != null && NativeJson.Str(chosen, "engine") != "qwen" ? chosen
                    : models?.OfType<JsonObject>().FirstOrDefault(x =>
                        NativeJson.Str(x, "engine") != "qwen" && NativeJson.Bool(x, "installed") == true)
                    ?? models?.OfType<JsonObject>().FirstOrDefault(x =>
                        NativeJson.Str(x, "engine") != "qwen" && NativeJson.Bool(x, "installed") == null);
                if (m == null)
                    bits.Add("No FLUX.1 Fill model is installed, so Paint area cannot run yet — download \"FLUX.1 Fill "
                        + (info.Profile == "16gb" ? "Q6_K" : "Q3_K_S") + "\" in Models.");
                else
                {
                    string native = "";
                    if (input is { } d)
                    {
                        long cap = (info.Profile switch
                        {
                            "16gb" => new[] { 1_500_000L, 900_000L },
                            "12gb" => new[] { 1_250_000L, 750_000L },
                            _ => new[] { 1_000_000L, 600_000L },
                        })[res == "safe" ? 1 : 0];
                        var scale = Math.Min(1.0, Math.Sqrt(cap / ((double)d.W * d.H)));
                        var dims = new[] { d.W, d.H }
                            .Select(v => Math.Max(16, (int)Math.Round(v * scale / 16.0) * 16)).ToArray();
                        while ((long)dims[0] * dims[1] > cap && dims.Max() > 16)
                            dims[Array.IndexOf(dims, dims.Max())] -= 16;
                        native = $"{dims[0]}x{dims[1]}";
                    }
                    bits.Add($"{NativeModels.ShortLabel(m)} · native {native} (16px grid) · final file "
                        + (input is { } i ? $"{i.W}x{i.H}" : "original") + " exact · "
                        + (s.Steps ?? NativeModels.AutoSteps(m)) + " steps" + (s.Steps != null ? " (override)" : " (auto)")
                        + $" · mask grown 8px, feather {s.MaskFeather}px");
                }
                break;
            }
            case "upscale":
            {
                string target = s.UpscaleScale == NativeUpscale.Ultrawide7680
                    ? batchCount > 0 ? "exact 7680x2160 for each 32:9 photo · " : "exact 7680x2160 ultrawide · "
                    : s.UpscaleScale == "4" ? "full native 4x · " : "";
                bits.Add(target
                    + (s.UpscaleModel == "remacri" ? "4x foolhardy Remacri (non-commercial)" : "RealESRGAN x4plus")
                    + " · " + (batchCount > 0 ? "each photo validated on its turn; one over the caps fails alone" : "deterministic, 1 result")
                    + " · no sampler steps, so phase and elapsed only");
                break;
            }
            case "background":
                bits.Add(s.BackgroundMethod == "solid"
                    ? "No model · final file " + (batchCount > 0 ? "each original size" : input is { } a ? $"{a.W}x{a.H}" : "original") + " exact"
                    : "BiRefNet matte 1024x1024 on CPU · final file "
                        + (batchCount > 0 ? "each original size" : input is { } b ? $"{b.W}x{b.H}" : "original")
                        + " exact · no steps, so phase and elapsed only");
                break;
            case "extend":
            {
                var presetKey = NativeJson.Str(route, "preset") ?? "";
                var preset = NativeJson.Obj(info.Presets, presetKey);
                if (chosen == null || preset == null)
                    bits.Add("No wallpaper model is installed, so Extend cannot run yet.");
                else
                {
                    bool qwen = NativeModels.IsQwen(chosen);
                    // Route-aware: the model's own size_table decides,
                    // so the v1 test never borrows v2's bigger canvas
                    // in the label while generating on its safe one.
                    var native = qwen
                        ? NativeJson.Obj(preset, NativeModels.SizeTable(chosen) ?? "qwen")?[res]
                            ?? NativeJson.Obj(preset, "qwen")?[res]
                        : NativeJson.Obj(NativeJson.Obj(preset, "flux"), res)?["generation"];
                    var final = presetKey == "ultrawide" && s.Ultrawide7680
                        ? "7680x2160 (Lanczos resize, NOT native 7680 generation)"
                        : NativeJson.SizeText(preset["final"]);
                    bits.Add($"{NativeModels.ShortLabel(chosen)} · native generation {NativeJson.SizeText(native)} · final file {final}"
                        + $" · {s.Steps ?? NativeModels.AutoSteps(chosen)} steps" + (qwen ? " a stage" : "") + (s.Steps != null ? " (override)" : " (auto)")
                        + (NativeModels.IsV1(chosen) ? " · Standard and Safe both use the roughly 1 MP safe canvas" : ""));
                }
                if (s.Transparent) bits.Add("Transparent version does not apply to Extend.");
                var extra = batchCount > 0 ? s.AlsoMake.Where(x => x != presetKey).ToList() : new List<string>();
                if (extra.Count > 0)
                    bits.Add($"Also making {string.Join(", ", extra)} per photo ({extra.Count + 1} frames x {batchCount} photos).");
                break;
            }
        }
        if (kind is "edit" or "logo" && s.Steps != null)
        {
            var (qwen, _, _, steps) = EditPlan();
            bits.Add("Steps override ignored: "
                + (qwen ? "Qwen" : "Klein") + $" is fixed at {steps}.");
        }
        if (kind == "create" && s.Steps != null)
        {
            var (qwen, _, steps) = CreatePlan();
            bits.Add(steps is { } n
                ? "Steps override ignored: "
                  + (qwen ? "Qwen" : "Klein") + $" is fixed at {n}."
                : "Steps override ignored: Qwen Create steps are fixed by its plan.");
        }
        if (kind is "upscale" or "background" && s.Steps != null)
            bits.Add("Steps do not apply to this tool.");
        if (kind is "mask_edit" or "upscale" && s.Transparent)
            bits.Add("The best-effort transparent version does not apply here.");
        return string.Join(" ", bits);
    }

    public static string ResultMeta(JsonObject x)
    {
        var bits = new List<string?>
        {
            NativeJson.Str(x, "kind"),
            "Native " + NativeJson.SizeText(x["native_generation_resolution"]),
            "Final " + NativeJson.SizeText(x["final_file_resolution"]),
            NativeJson.Str(x, "model"),
            NativeJson.Str(x, "mode"),
            NativeJson.Long(x, "seed") is { } seed ? "seed " + seed : null,
            NativeJson.Str(x, "kind") == "logo"
                ? NativeJson.Bool(x, "trim_logo") == false
                    ? "transparent PNG, margins kept" : "transparent PNG, empty margins trimmed"
                : null,
            NativeJson.Str(x, "kind") == "logo"
                && NativeJson.Str(x, "intermediate_file") is { Length: > 0 }
                ? NativeEditModel.Short(NativeJson.Str(x, "logo_model_key")
                      ?? NativeJson.Str(x, "stage1_model_key")
                      ?? NativeJson.Str(x, "edit_model_key"))
                  + " intermediate kept" : null,
            NativeJson.Bool(x, "prompt_auto_described") == true ? "prompt auto-described" : null,
            NativeJson.Bool(x, "input_transparency_flattened_on_white") == true ? "Transparency flattened on white" : null,
            x["oom_fallback_from"] != null ? "OOM Safe fallback" : null,
            NativeJson.Str(x, "upscale_method") == "wallpaper_state"
                ? "full-resolution wallpaper layers"
                : NativeJson.Str(x, "kind") == "upscale" ? "finished pixels only"
                : NativeJson.Str(x, "wallpaper_state") == "stored"
                    ? "full-resolution upscale data stored"
                : NativeJson.Str(x, "wallpaper_state") == "missing"
                    ? "upscale data could not be stored"
                // Only a card restored from History can carry these
                // two: the data was cleared (or went missing) since
                // the wallpaper was made, or it predates 1.6.1.
                : NativeJson.Str(x, "wallpaper_state") == "cleared"
                    ? "full-resolution upscale data cleared or missing — plain upscale only"
                : NativeJson.Str(x, "wallpaper_state") == "plain"
                    ? "plain upscale only (no full-resolution wallpaper data)" : null,
            // Last on purpose: a full sentence, not a fragment, so
            // it reads as the closing note of the meta line.
            NativeJson.Str(x, "auto_describe_note"),
        };
        return string.Join("  ·  ", bits.Where(b => !string.IsNullOrWhiteSpace(b)));
    }
}

// ---- saved batch queue ---------------------------------------------------
// <root>/app-data/native-batch/state.json plus files/<id><ext> copies of
// the sources, so a moved USB stick or a closed window cannot lose the
// queue.  State is rewritten atomically (temp file + replace) after every
// item, every recorded result and every job start.

public sealed class NativeBatchItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Rel { get; set; } = "";
    public string Name { get; set; } = "";
    public string StoredFile { get; set; } = "";   // relative to the batch folder
    public string Status { get; set; } = "queued"; // queued/running/done/failed/partial/cancelled
    public string Detail { get; set; } = "Queued";
    public List<string> Errors { get; set; } = new();
    public int OutputsDone { get; set; }
    public List<string> CompletedOutputs { get; set; } = new();
    public List<string> ResultFiles { get; set; } = new();
    // Output token -> result files recorded for it, so a job whose output
    // was already seen is never generated twice on resume.
    public Dictionary<string, List<string>> OutputResults { get; set; } = new();
    public string? CurrentJobId { get; set; }
    public string? CurrentOutput { get; set; }
}

public sealed class NativeBatchState
{
    public int Version { get; set; } = 1;
    public string Prompt { get; set; } = "";
    public JsonObject? Settings { get; set; }
    public string SavedAt { get; set; } = "";
    public List<NativeBatchItem> Items { get; set; } = new();
}

public static class NativeBatchStore
{
    public static string Dir(string root) => Path.Combine(root, "app-data", "native-batch");
    public static string StatePath(string root) => Path.Combine(Dir(root), "state.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(NativeBatchState state) => JsonSerializer.Serialize(state, Options);
    public static NativeBatchState? Deserialize(string json)
    {
        try { return JsonSerializer.Deserialize<NativeBatchState>(json, Options); }
        catch { return null; }
    }

    public static void Save(string root, NativeBatchState state)
    {
        var dir = Dir(root);
        Directory.CreateDirectory(dir);
        state.SavedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var temp = Path.Combine(dir, "state.json." + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllText(temp, Serialize(state));
        File.Move(temp, StatePath(root), overwrite: true);
    }

    /// Saved state with only the items whose copied source still exists,
    /// or null when there is nothing worth offering.
    public static NativeBatchState? Load(string root)
    {
        try
        {
            if (!File.Exists(StatePath(root))) return null;
            var state = Deserialize(File.ReadAllText(StatePath(root)));
            if (state == null) return null;
            state.Items = state.Items
                .Where(i => i.StoredFile != "" && File.Exists(Path.Combine(Dir(root), i.StoredFile)))
                .ToList();
            return state.Items.Count > 0 ? state : null;
        }
        catch { return null; }
    }

    public static void Clear(string root)
    {
        try { if (Directory.Exists(Dir(root))) Directory.Delete(Dir(root), recursive: true); }
        catch { /* a locked copy is not worth crashing the window over */ }
    }

    /// What one photo still owes.  Completed tokens are skipped.  A token
    /// with a recorded in-progress job stays in the list so the runner can
    /// pick that job up (or confirm its recorded result) instead of
    /// generating it again; a frame that ended in error or cancel stays
    /// owed, so Retry failed really retries it.
    public static List<string> Todo(NativeBatchItem item, IEnumerable<string> outputs) =>
        outputs.Where(o => !item.CompletedOutputs.Contains(o)).ToList();

    /// Fold recorded-but-unconfirmed outputs into completed.  Called when
    /// the backend no longer knows the in-progress job: the recorded file
    /// is real, so regenerating would only duplicate it (extra candidates
    /// that never landed stay missing -- Reset queue is the way back).
    public static void ConfirmRecorded(NativeBatchItem item)
    {
        foreach (var (token, files) in item.OutputResults)
            if (files.Count > 0 && !item.CompletedOutputs.Contains(token))
                item.CompletedOutputs.Add(token);
        item.CurrentJobId = null;
        item.CurrentOutput = null;
    }
}

// ---- deleting a finished result -------------------------------------------
// One backend call deletes the history entry and the actual output PNG
// (POST /delete-result); everything here is the window's side of it,
// kept WinForms-free so the batch bookkeeping is unit-tested.  A done
// photo whose file panhead2016 deleted must stay done (deleting a bad logo
// is not a request to generate it again on the next Generate), but no
// saved queue, resume or ZIP may still point at the missing file.

public static class NativeDelete
{
    /// Exactly the backend contract: the output PNG name, plus the
    /// history id only when one is really known (a result card from a
    /// job has none; the History dialog does).
    public static JsonObject Body(string file, string? historyId)
    {
        var body = new JsonObject { ["file"] = file };
        if (!string.IsNullOrWhiteSpace(historyId)) body["id"] = historyId;
        return body;
    }

    /// Every output name one delete really removed: the card's own
    /// file, plus whatever companions the backend reports -- a
    /// best-effort transparent version, a Cut out a logo Klein
    /// intermediate, or a plain list of deleted files.  Read
    /// generically, because the window's job is only to stop
    /// pointing at missing PNGs, whichever name the backend gave
    /// the cleanup; a response with none of them is just the file.
    public static List<string> DeletedNames(JsonObject? answer, string file)
    {
        var names = new List<string> { file };
        void Add(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                names.Add(name!);
        }
        foreach (var key in new[] { "transparent_files", "intermediate_files",
                                    "companion_files", "deleted_files" })
            foreach (var v in (NativeJson.Arr(answer, key) ?? new JsonArray())
                         .OfType<JsonValue>())
                if (v.TryGetValue<string>(out var name)) Add(name);
        Add(NativeJson.Str(answer, "intermediate_file"));
        Add(NativeJson.Str(answer, "transparent_file"));
        return names;
    }

    /// The one confirmation, naming the file and saying plainly that
    /// both the history entry and the actual output file go.  When the
    /// output is also the current input, it says the input is cleared
    /// too, before it happens.
    public static string ConfirmText(string file, bool isCurrentInput,
        bool hasIntermediate = false) =>
        $"Delete {file}?\r\n\r\nThis removes its history entry and deletes the actual output file from the output folder. It cannot be undone."
        + (hasIntermediate
            ? "\r\n\r\nIts opaque stage-1 intermediate is deleted with it."
            : "")
        + (isCurrentInput
            ? "\r\n\r\nIt is also your current input image, so the input will be cleared."
            : "");

    /// The Delete all confirmation (2.0.3): how many files, in which
    /// folder, and what else goes with them -- Results, the History
    /// entries and the stored originals -- said before it happens,
    /// with the cannot-be-undone plain.  When every file is already
    /// gone but History rows still point at the folder, the count
    /// line says that instead of pretending there are files.
    public static string AllConfirmText(int files, int historyRows, string folder) =>
        (files > 0
            ? $"Delete all {files} files in {folder}?\r\n\r\n"
            : $"No result files are left in {folder}, but {historyRows} History entries still point there.\r\n\r\n")
        + "This clears Results and removes their History entries and stored originals. It cannot be undone.";

    /// Every file name one Delete all really removed, companions
    /// included, as the backend lists them in deleted_files.
    public static List<string> AllDeletedNames(JsonObject? answer)
    {
        var names = new List<string>();
        foreach (var v in (NativeJson.Arr(answer, "deleted_files") ?? new JsonArray())
                     .OfType<JsonValue>())
            if (v.TryGetValue<string>(out var name)
                && !string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                names.Add(name);
        return names;
    }

    /// The History ids one Delete all removed, so the window can
    /// mark exactly those results gone (a same-named result in
    /// another folder is a different result and stays).
    public static List<string> AllRemovedIds(JsonObject? answer)
    {
        var ids = new List<string>();
        foreach (var v in (NativeJson.Arr(answer, "removed_ids") ?? new JsonArray())
                     .OfType<JsonValue>())
            if (v.TryGetValue<string>(out var id)
                && !string.IsNullOrWhiteSpace(id) && !ids.Contains(id))
                ids.Add(id);
        return ids;
    }

    /// The Delete all outcome line: the count and the folder when it
    /// all went, and when some files would not delete, how many were
    /// kept -- with the first one's name and reason, never swallowed.
    public static string AllOutcomeText(int deleted, string folder,
        int failedCount, string? firstFailure) =>
        failedCount == 0
            ? $"Deleted {deleted} files from {folder} and cleared Results."
            : $"Deleted {deleted} files from {folder}. {failedCount} couldn't be deleted, "
              + $"so {(failedCount == 1 ? "its result and History entry were" : "their results and History entries were")} kept"
              + (string.IsNullOrWhiteSpace(firstFailure) ? "." : $" — {firstFailure}");

    /// Take every reference to `file` out of the batch: the ZIP list
    /// and each frame's recorded results.  CompletedOutputs and
    /// OutputsDone deliberately stay, so a resumed queue neither
    /// crashes on a missing file nor quietly regenerates work panhead2016
    /// threw away; Reset queue is the way to run it again.  Returns
    /// how many references went.
    public static int ScrubBatch(IEnumerable<NativeBatchItem> items, string file)
    {
        int removed = 0;
        foreach (var item in items)
        {
            int here = item.ResultFiles.RemoveAll(f => f == file);
            foreach (var files in item.OutputResults.Values)
                here += files.RemoveAll(f => f == file);
            if (here == 0) continue;
            removed += here;
            if (item.Status == "done" && item.ResultFiles.Count == 0)
                item.Detail = "Done \u00b7 output deleted";
        }
        return removed;
    }
}

/// Which Explorer window is showing a folder, as pure logic.
/// Explorer reports a window's folder as a file: URL (spaces and
/// other characters escaped, forward slashes), while PanGen knows
/// the plain Windows path, so the two only ever meet here.
public static class NativeExplorerFolder
{
    /// True when an Explorer LocationURL (or a plain path) is this
    /// exact folder -- never a parent, a child, or a sibling whose
    /// name merely starts the same way.
    public static bool SameFolder(string? location, string? folder)
    {
        string? there = NativeProcessOwnership.NormalizeWindowsPath(PathOf(location));
        string? here = NativeProcessOwnership.NormalizeWindowsPath(folder);
        return there != null && here != null
            && there.Equals(here, StringComparison.OrdinalIgnoreCase);
    }

    /// A file: URL as the Windows path it names; anything else
    /// unchanged.  Written out by hand rather than through Uri, so
    /// a drive path settles the same way in the Linux tests as on
    /// panhead2016's PC.
    public static string? PathOf(string? location)
    {
        string s = (location ?? "").Trim();
        if (!s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return s.Length == 0 ? null : s;
        s = Uri.UnescapeDataString(s[5..]);
        if (s.StartsWith("///", StringComparison.Ordinal)) return s[3..];
        if (s.StartsWith("//", StringComparison.Ordinal)) return @"\\" + s[2..];
        return s;
    }

    /// The window to bring forward: one that appeared because of
    /// this click if there is one (on Windows 11 that is the active
    /// tab Explorer just opened, not an older inactive tab showing
    /// the same folder), otherwise the one already showing it.
    public static long? PickWindow(IReadOnlyList<long> matching,
                                   IReadOnlyCollection<long> before)
    {
        foreach (long hwnd in matching)
            if (!before.Contains(hwnd)) return hwnd;
        return matching.Count > 0 ? matching[0] : null;
    }
}

/// One history result, ready to put back on the main screen as a
/// single rerun.  Since 1.6.1 a wallpaper's stored original (or an
/// upscale's parent) is named by result ID here and fetched from
/// local app-data; other tools still copy no original.
public sealed record NativeHistoryRerun(
    NativeSettings Settings, string Prompt, string? SourceName, string? File,
    string? ResultId = null, string? GenerationId = null,
    string? ParentResultId = null, bool PromptAutoDescribed = false)
{
    public string Route => Settings.Action;
    public bool NeedsImage => Route != "create";
    public bool NeedsMask => Route == "mask_edit";
    /// What the seed field shows.  Never empty for a generated
    /// rerun (Normalize refuses one with no recorded seed); only the
    /// deterministic tools, which have no seed at all, leave it blank.
    public string SeedText => Settings.Seed?.ToString(CultureInfo.InvariantCulture) ?? "";
}

/// Either a rerun or one plain reason there is not one -- never a
/// half-applied entry and never silence.
public sealed record NativeHistoryRerunResult(NativeHistoryRerun? Rerun, string? Error);

/// History -> the composer, as pure logic.  panhead2016, 2026-12-15:
/// "Rerun just doesnt work."  The old path did apply a current Qwen
/// entry, but only as a small status line, with the seed hidden in
/// Advanced and Generate disabled for want of the photo history
/// never copied; older entries could also land values the window
/// cannot send back at all (a logo/general route, a wide/tall/phone
/// shape, "full" resolution, Klein's 4 steps, which the 10-to-60
/// steps box then refused).  This settles every one of those before
/// anything on screen changes, so the window can either apply the
/// whole rerun and say what happens next, or leave History open
/// with the reason.
///
/// The entry is app/wallpaper_app.py record_history verbatim: the
/// whitelisted settings the job was sent with, plus top-level route,
/// output, model_key, seed, prompt, prompt_sent, source_name and
/// file.  The top level is what actually ran, so a concrete
/// top-level output, model_key or seed outranks the settings copy
/// (a tool's "upscale"/"background"/"logo" output token is a
/// route, not a size, and never does).  A rerun is one result, so candidates go
/// back to 1 and also-make frames are cleared: the seed in history
/// is this file's own seed, and keeping the batch's other frames
/// would quietly run jobs nobody asked for.
public static class NativeRerun
{
    private static string Key(string? value) => (value ?? "").Trim().ToLowerInvariant();

    /// 1.6.1: the input this rerun is KNOWN to belong to, if any.
    /// A known parent/original replaces whatever is loaded -- running
    /// it on a different already-loaded image would be a different
    /// job wearing the rerun's settings.  Edit/logo and old entries
    /// have no stored input and keep the current/picker semantics.
    public static string? StoredInput(NativeHistoryRerun rerun) =>
        rerun.Route == "upscale" && NativeUpscale.IsResultId(rerun.ParentResultId)
            ? "parent"
            : rerun.Route == "extend" && NativeUpscale.IsResultId(rerun.GenerationId)
                && NativeUpscale.IsResultId(rerun.ResultId)
                ? "original" : null;

    private static NativeHistoryRerunResult Fail(string reason) =>
        new(null, "This history entry cannot be rerun: " + reason
            + " Nothing was changed.");

    public static NativeHistoryRerunResult Normalize(JsonObject? entry)
    {
        if (entry == null) return Fail("there is no entry to read.");
        string route = Key(NativeJson.Str(entry, "route"));
        bool justLogo = NativeHistoryFilter.IsJustLogo(entry);
        // Logo and General were the pre-unified Klein screens; both
        // are Create now, with their shapes mapped below.  A Just the
        // logo entry says so in its own settings (IsJustLogo) and is
        // the logo action, never a Create wearing its name.
        string action = route switch
        {
            "extend" or "edit" or "create" or "mask_edit" or "upscale" or "background" => route,
            "logo" when justLogo => "logo",
            "logo" or "general" => "create",
            "" => "",
            _ => "?",
        };
        if (action == "") return Fail("it does not say what kind of job made it.");
        if (action == "?")
            return Fail($"\"{NativeJson.Str(entry, "route")}\" is not a job this window knows.");

        var saved = NativeJson.Obj(entry, "settings");
        var s = new NativeSettings().With(saved);
        s.Action = action;
        // model_key is the wallpaper model and only that: an edit,
        // logo or create entry carrying one anyway must not rerun it
        // as the wallpaper pick.
        if (action is not ("edit" or "logo" or "create")
            && NativeJson.Str(entry, "model_key") is { Length: > 0 } modelKey)
            s.Model = modelKey;
        // The exact model that ran, top level first, then the
        // settings copy history recorded.  An entry from before
        // these picks recorded neither because Klein was the only
        // model there was -- so Klein, exactly, never the dynamic
        // default of today.  Missing or wrong-profile Qwen stays
        // picked and the backend refuses it plainly.
        if (action == "edit")
            s.EditModel = NativeEditModel.Valid(NativeJson.Str(entry, "edit_model_key"))
                ?? s.EditModel ?? NativeEditModel.Klein;
        if (action == "logo")
            s.LogoModel = NativeEditModel.Valid(NativeJson.Str(entry, "logo_model_key"))
                ?? NativeEditModel.Valid(NativeJson.Str(entry, "stage1_model_key"))
                ?? NativeEditModel.Valid(NativeJson.Str(entry, "edit_model_key"))
                ?? s.LogoModel ?? NativeEditModel.Klein;
        if (action == "create")
            s.CreateModel = NativeEditModel.Valid(NativeJson.Str(entry, "create_model_key"))
                ?? s.CreateModel
                ?? NativeEditModel.Valid(NativeJson.Str(entry, "model_key"))
                ?? NativeEditModel.Klein;
        // Present at the top level means what ran, a tool's null
        // included; only an entry with no seed key at all keeps the
        // settings copy.
        if (entry.ContainsKey("seed")) s.Seed = NativeJson.Long(entry, "seed");
        // What ran, again: a top-level trim choice outranks the
        // settings copy, and either one is the tick the rerun shows.
        if (NativeJson.Bool(entry, "trim_logo") is { } trimLogo) s.TrimLogo = trimLogo;
        s.Attempts = 1;
        s.AlsoMake = new List<string>();
        // Klein is distilled and recorded 4 steps; the steps box is
        // the wallpaper/mask override and takes 10 to 60, so anything
        // outside that is blank (auto) rather than a Generate that
        // refuses a number history itself put there.
        if (s.Steps is < 10 or > 60) s.Steps = null;
        s.Guidance = Math.Clamp(s.Guidance, 1, 60);
        // Top-level mode is what actually ran (an OOM Safe retry
        // included), so it outranks the settings copy's resolution.
        if (Key(NativeJson.Str(entry, "mode")) is "full" or "standard" or "safe")
            s.Resolution = Key(NativeJson.Str(entry, "mode"));
        s.Resolution = Key(s.Resolution) switch
        {
            // "full" was the 16GB FLUX/Qwen mode key; the picker has
            // called that Standard since the unified window, and the
            // backend resolves Standard back to it.
            "full" or "standard" or "" => "standard",
            "safe" => "safe",
            var other => other,
        };
        if (s.Resolution is not ("standard" or "safe"))
            return Fail($"\"{s.Resolution}\" is not a resolution this window knows.");

        // Size: the concrete top-level output first, then the
        // settings copy.  Legacy shapes map to the Create size that
        // means the same frame; a route token or a name nobody knows
        // is not a size at all.
        string Mapped(string key) => key switch
        {
            "wide" => "landscape",
            "tall" => "portrait",
            "phone" => "iphone",
            _ => key,
        };
        bool IsSize(string key) =>
            NativeCatalog.Outputs.Any(o => o.Key == Mapped(key));
        string top = Key(NativeJson.Str(entry, "output"));
        string fromSettings = Key(NativeJson.Str(saved, "output"));
        string? chosen = IsSize(top) && top != "auto" ? Mapped(top)
            : IsSize(fromSettings) ? Mapped(fromSettings)
            : IsSize(top) ? Mapped(top)
            : null;
        switch (action)
        {
            case "extend":
                if (chosen == null)
                    return Fail("it does not say which wallpaper size it made.");
                if (chosen != "auto" && !NativeCatalog.FixedOutputs.Contains(chosen))
                    return Fail($"\"{chosen}\" is not a wallpaper size.");
                s.Output = chosen;
                break;
            case "create":
                if (chosen == null)
                    return Fail("it does not say which size it made.");
                if (chosen == "original")
                    return Fail("Create has no original size to go back to.");
                s.Output = chosen;
                break;
            case "upscale":
                s.Output = "auto";   // the image's own shape, scaled
                if (s.UpscaleScale is not ("2" or "4" or "custom" or NativeUpscale.Ultrawide7680))
                    return Fail($"\"{s.UpscaleScale}\" is not an upscale size this window knows.");
                if (s.UpscaleScale == "custom" && s.UpscaleWidth is not >= 16)
                    return Fail("it was a custom-width upscale, but the width was not recorded.");
                if (s.UpscaleModel is not ("realesrgan" or "remacri"))
                    return Fail($"\"{s.UpscaleModel}\" is not an upscale model this window knows.");
                break;
            case "background":
                s.Output = "original";
                if (s.BackgroundMethod is not ("ai" or "solid"))
                    return Fail($"\"{s.BackgroundMethod}\" is not a background method this window knows.");
                break;
            case "logo":
                // The frame stage 1 starts from; "logo" at the top level
                // is the route token, and trimming decides the rest.
                s.Output = "original";
                break;
            default:   // edit, mask_edit: always the photo's own size
                s.Output = "original";
                break;
        }

        // A legacy logo's own prompt is only the words he typed; the
        // prompt actually sent carries the theme, style and
        // background, so that is the one Create can rerun.  Everything
        // else keeps the user's prompt, never the backend's dressed-up
        // copy -- Cut out a logo above all, where the box holds only his
        // extra instructions and blank is a real answer.
        string prompt = route == "logo" && !justLogo
                && NativeJson.Str(entry, "prompt_sent") is { } sent
                && !string.IsNullOrWhiteSpace(sent)
            ? sent
            : NativeJson.Str(entry, "prompt") ?? "";
        if (action == "extend")
            // The exact old "same empty background" prefill becomes
            // the current one, and a background-only entry gets it;
            // an edited prompt comes back character for character.
            prompt = NativeTasks.PrefillWallpaperPrompt(prompt);
        else if (action is "upscale" or "background")
            prompt = "";   // no prompt runs these, so none is left lying in the box
        else if (action != "logo" && string.IsNullOrWhiteSpace(prompt))
            return Fail("its prompt was not recorded.");
        // A generated result without its seed is not a rerun, it is a
        // fresh random job wearing the old prompt -- and an empty
        // seed field is exactly the invisible difference panhead2016
        // could not see.  Upscale and Remove background are
        // deterministic and recorded no seed because none exists.
        if (action is not ("upscale" or "background") && s.Seed == null)
            return Fail("its seed was not recorded, so the seed field would be empty and the result would be a different random one.");

        return new NativeHistoryRerunResult(new NativeHistoryRerun(
            s, prompt,
            NativeJson.Str(entry, "source_name") is { Length: > 0 } source ? source : null,
            NativeJson.Str(entry, "file") is { Length: > 0 } file ? file : null,
            NativeJson.Str(entry, "result_id") ?? NativeJson.Str(entry, "id"),
            NativeJson.Str(entry, "generation_id"),
            NativeJson.Str(entry, "parent_result_id"),
            NativeJson.Bool(entry, "prompt_auto_described") == true), null);
    }

    /// The rerun in one line for the banner, seed included, because
    /// the seed sitting hidden in Advanced was half of "nothing
    /// happened".  `modelLabel` is the model that will actually run,
    /// which only the window knows (an uninstalled saved model is
    /// substituted there and named beside this line).
    public static string Summary(NativeHistoryRerun rerun, string modelLabel)
    {
        var s = rerun.Settings;
        string task = rerun.Route switch
        {
            "extend" => "Wallpaper",
            "logo" => "Cut out a logo",
            "mask_edit" => "Paint an area",
            "background" => "Remove background",
            "upscale" => "Upscale",
            "create" => "Create",
            _ => "Edit",
        };
        string size = rerun.Route switch
        {
            "upscale" => s.UpscaleScale switch
            {
                NativeUpscale.Ultrawide7680 => "7680x2160 exact",
                "4" => "full 4x",
                "custom" => $"custom width {s.UpscaleWidth}px",
                _ => "2x",
            },
            "extend" or "create" => s.Output switch
            {
                "iphone" => "iPhone",
                "ipad" => "iPad",
                "ultrawide" => "Ultrawide",
                "mac" => "Mac",
                "3840" => "3840x2160",
                "2560" => "2560x1440",
                "1920" => "1920x1080",
                "square" => "Square",
                "landscape" => "Landscape",
                "portrait" => "Portrait",
                _ => "Auto",
            },
            "logo" => s.TrimLogo
                ? "transparent PNG, empty margins trimmed"
                : "transparent PNG, margins kept",
            _ => "original size",
        };
        var parts = new List<string> { task, size };
        if (!string.IsNullOrWhiteSpace(modelLabel)) parts.Add(modelLabel);
        if (s.Seed is { } seed) parts.Add("seed " + seed.ToString(CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }

    /// The prompt that is back in the prompt box, named in the banner
    /// too: in the same-state case the box looks untouched, so the
    /// banner has to prove which prompt Generate will send.
    public static string PromptLine(NativeHistoryRerun rerun)
    {
        if (rerun.Route is "upscale" or "background") return "No prompt needed.";
        if (rerun.Route == "logo" && string.IsNullOrWhiteSpace(rerun.Prompt))
            return "No extra instructions.";
        string prompt = string.Join(" ",
            rerun.Prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (prompt.Length > 140) prompt = prompt[..140].TrimEnd() + "…";
        // An auto-described prompt says so wherever the prompt is
        // named: it was written by PanGen, not typed, and it is in
        // the box now to edit like any other prompt.
        return (rerun.Route == "logo" ? "Extra instructions: "
            : rerun.PromptAutoDescribed ? "Prompt (auto-described): "
            : "Prompt: ") + prompt;
    }

    /// One banner shape for every stage of a rerun -- ready, photo
    /// added, running, finished -- so the job, its seed and its
    /// prompt never drop off screen between History and the result.
    public static string BannerText(string next, NativeHistoryRerun rerun,
        string summary, string? note = null) =>
        next + "\r\n" + summary + ". " + PromptLine(rerun)
        + (note == null ? "" : " " + note);

    /// What the job actually did, in the same banner.  A rerun that
    /// ends in silence (or in a small status line under a progress
    /// bar) is the original bug one step later, so done names the
    /// file on the right and a failure or cancel says the settings
    /// are still there to press Generate again.
    public static string FinishedText(NativeHistoryRerun rerun, string summary,
        string status, IReadOnlyList<string> files, string message)
    {
        string next = status switch
        {
            "done" when files.Count > 0 =>
                $"Rerun finished — {string.Join(", ", files)} is on the right.",
            "done" =>
                "Rerun finished, but the backend reported no output file. Check the output folder before running it again.",
            "cancelled" =>
                "Rerun cancelled. The prompt and settings are still filled in — press Generate to run it again.",
            _ => "Rerun failed"
                + (string.IsNullOrWhiteSpace(message) ? "." : ": " + message.Trim())
                + " The prompt and settings are still filled in — press Generate to try again.",
        };
        return BannerText(next, rerun, summary);
    }

    /// The one question before a single rerun replaces a batch:
    /// how many queued or unfinished photos will not run, not just
    /// that a queue exists.
    public static string BatchWarning(int total, int unfinished, int done) =>
        "Rerun this one result? That clears the current batch queue and its saved copy: "
        + $"{unfinished} queued or unfinished {(unfinished == 1 ? "photo" : "photos")} will not run "
        + $"({total} {(total == 1 ? "photo" : "photos")} total, {done} already done). "
        + "Finished PNGs stay in the output folder.";
}

// ---- Qwen model variants, UI state and small pure rules ------------------

/// The wallpaper model contract, read from the backend rather than
/// guessed in the window.  On 16 GB the backend orders the picker
/// qwen_v2_training_prompt (the 1.1 default), qwen_outpaint
/// (Qwen v2 · Original), qwen_v1_zoom_out, then FLUX, and each model may carry
/// qwen_variant, size_table (qwen / qwen_v1) and auto_steps.  The
/// window keeps that order exactly, shows the label prefix before
/// the long explanation, and only falls back to the key when an
/// older backend sent no structured fields.  Nothing here invents
/// a Qwen row, so a 12 GB install that was never offered one stays
/// exactly as clean as it was.
public static class NativeModels
{
    public static string ShortLabel(JsonObject? model) =>
        (NativeJson.Str(model, "label") ?? NativeJson.Str(model, "key") ?? "")
            .Split(" — ")[0].Trim();

    public static bool IsQwen(JsonObject? model) =>
        NativeJson.Str(model, "engine") == "qwen";

    /// The settings engine value ("qwen" / "flux_fill" / "klein9b"
    /// / "krea2" / "full_frame") a model row belongs to; rows
    /// without an engine field are FLUX, as the backend's own
    /// default has it.
    public static string EngineOf(JsonObject? model) =>
        NativeJson.Str(model, "engine") switch
        {
            "qwen" => "qwen",
            "klein9b" => "klein9b",
            "krea2" => "krea2",
            "full_frame" => "full_frame",
            "ideogram" => "ideogram",
            "moss" => "moss",
            _ => "flux_fill",
        };

    /// The model rows one engine's picker shows (2.1.0): Qwen's
    /// staged routes under Qwen, the FLUX.1 Fill quants under
    /// FLUX Fill -- never a mix, so a Qwen prompt preset can never
    /// label a Fill run or the reverse.
    public static List<JsonObject> ForEngine(
        IEnumerable<JsonObject> models, string? engine) =>
        models.Where(m => EngineOf(m) == (engine ?? "qwen")).ToList();

    /// Which preset size table this model really generates from.
    /// qwen_v1 is its own table (Standard and Safe are both the
    /// roughly 1 MP safe canvas); everything else Qwen is qwen.
    public static string? SizeTable(JsonObject? model)
    {
        if (!IsQwen(model)) return null;
        string? table = NativeJson.Str(model, "size_table");
        if (table is "qwen" or "qwen_v1") return table;
        string variant = (NativeJson.Str(model, "qwen_variant") ?? "").ToLowerInvariant();
        string key = NativeJson.Str(model, "key") ?? "";
        return variant.Contains("v1") || key == "qwen_v1_zoom_out" ? "qwen_v1" : "qwen";
    }

    public static int AutoSteps(JsonObject? model) =>
        NativeJson.Int(model, "auto_steps") is { } steps and > 0 and <= 60
            ? steps : IsQwen(model) ? 25 : 28;

    public static bool IsV1(JsonObject? model) => SizeTable(model) == "qwen_v1";

    /// Backend default rule, mirrored for refresh: a usable pick
    /// stays, else the backend's default, else the profile default,
    /// then FLUX, and another Qwen route only when nothing else is usable.
    public static string? PickKey(IEnumerable<JsonObject> models,
        string? preferred, string? backendDefault)
    {
        var usable = models.Where(m => NativeJson.Bool(m, "installed") != false).ToList();
        string? Key(JsonObject? m) => NativeJson.Str(m, "key");
        if (usable.Any(m => Key(m) == preferred)) return preferred;
        if (usable.Any(m => Key(m) == backendDefault)) return backendDefault;
        return Key(usable.FirstOrDefault(m => NativeJson.Bool(m, "default") == true)
            ?? usable.FirstOrDefault(m => !IsQwen(m))
            ?? usable.FirstOrDefault());
    }

    /// The one-time 1.0-to-1.1 remembered-model migration.  PanGen
    /// 1.0 saved its Current default exactly like an explicit choice,
    /// so an unmarked qwen_outpaint moves once to Qwen v2
    /// when that route is usable.  Other remembered models stay put,
    /// a missing/unusable remembered model uses the backend default,
    /// and the returned marker is always set: later explicit choices,
    /// Qwen v2 · Original included, are never overridden again.
    public static string? InitialPreferred(IEnumerable<JsonObject> models,
        string? remembered, string? backendDefault, bool migrated,
        out bool nowMigrated)
    {
        nowMigrated = true;
        var rows = models.ToList();
        bool Usable(string? key) => key != null && rows.Any(m =>
            NativeJson.Str(m, "key") == key
            && NativeJson.Bool(m, "installed") != false);
        if (!migrated && remembered == "qwen_outpaint"
            && Usable("qwen_v2_training_prompt"))
            return "qwen_v2_training_prompt";
        return Usable(remembered) ? remembered : backendDefault;
    }
}

/// Seeds wrap inside the backend range instead of overflowing it.
public static class NativeSeeds
{
    public const long Max = 2_147_483_647L;
    public static long Offset(long seed, long offset) =>
        ((seed + offset) % (Max + 1) + Max + 1) % (Max + 1);
}

/// A route note is not always an error.  "Add a photo" is simply
/// the next step, and painting it red made a fresh window look
/// broken; a missing model or a dead backend is a real problem.
public enum NativeNoteKind { Info, Neutral, Error }

public static class NativeNotes
{
    public static NativeNoteKind ForRoute(string? error, bool missingModel)
    {
        if (missingModel) return NativeNoteKind.Error;
        if (string.IsNullOrWhiteSpace(error)) return NativeNoteKind.Info;
        string e = error.ToLowerInvariant();
        return e.Contains("needs one") || e.Contains("needs an image")
            || e.Contains("add one") || e.Contains("add an image")
            || e.Contains("paint") && e.Contains("area")
            || e.Contains("describe") || e.Contains("working out the route")
            || e.Contains("no image") || e.Contains("needs a photo")
            ? NativeNoteKind.Neutral : NativeNoteKind.Error;
    }
}

/// Whether a recorded batch job is really forgotten, or the local
/// backend merely hiccuped.  Only "unknown" may confirm recorded
/// results or generate again; a transient failure keeps the job id
/// so the same job is picked up later instead of duplicated.
public enum NativeJobLookup { Known, Unknown, Transient }

public static class NativeJobResume
{
    public static NativeJobLookup Classify(int status, string? message)
    {
        string m = (message ?? "").ToLowerInvariant();
        if (status == 404 || m.Contains("unknown job") || m.Contains("no such job"))
            return NativeJobLookup.Unknown;
        return status is >= 200 and < 300 ? NativeJobLookup.Known : NativeJobLookup.Transient;
    }
}

/// History search and plain route names.  Search covers what panhead2016
/// can actually remember: prompt words, source, file, model, size
/// or seed.  The route filter is the backend route, never a guess --
/// with one entry-level exception, because "logo" has meant two
/// jobs: the pre-unified Logo screen (a Create, wide/tall shapes and
/// all) and Cut out a logo.  IsJustLogo tells them apart from what
/// the entry itself recorded, so an old created logo stays under
/// Created and reruns as Create, and a new one never does.
public static class NativeHistoryFilter
{
    private static string Key(string? value) => (value ?? "").Trim().ToLowerInvariant();

    /// A Cut out a logo entry, as the backend records one: route
    /// "logo" with the logo action and trim choice in its settings,
    /// the "logo" output token, and its stage-1 intermediate.  Any one
    /// of those marks it; a legacy Logo entry has none of them (its
    /// settings carry no action, its output is a shape).
    public static bool IsJustLogo(JsonObject? entry)
    {
        if (entry == null || Key(NativeJson.Str(entry, "route")) != "logo") return false;
        var settings = NativeJson.Obj(entry, "settings");
        return Key(NativeJson.Str(settings, "action")) == "logo"
            || NativeJson.Bool(settings, "trim_logo") != null
            || NativeJson.Bool(entry, "trim_logo") != null
            || Key(NativeJson.Str(entry, "output")) == "logo"
            || NativeJson.Str(entry, "intermediate_file") is { Length: > 0 };
    }

    public static string RouteLabel(string? route) => (route ?? "").ToLowerInvariant() switch
    {
        "extend" => "Wallpaper",
        "mask_edit" => "Painted edit",
        "background" => "Transparent PNG",
        "upscale" => "Upscaled",
        "create" or "logo" or "general" => "Created",
        "edit" => "Edited",
        var other => other == "" ? "Result" : other,
    };

    /// The label one entry is shown under, Cut out a logo included.
    public static string EntryLabel(JsonObject entry) =>
        IsJustLogo(entry) ? "Cut out a logo" : RouteLabel(NativeJson.Str(entry, "route"));

    /// What stands in for a blank prompt, by job: a logo run with no
    /// extra instructions was not "background only", and neither was
    /// an upscale.
    public static string PromptText(JsonObject entry) =>
        NativeJson.Str(entry, "prompt") is { } prompt && !string.IsNullOrWhiteSpace(prompt)
            ? prompt
            : IsJustLogo(entry) ? "(no extra instructions)"
            : Key(NativeJson.Str(entry, "route")) switch
            {
                "extend" => "(background only)",
                "upscale" or "background" => "(no prompt needed)",
                _ => "(no prompt)",
            };

    public static bool Matches(JsonObject entry, string? search, string? route)
    {
        string actual = Key(NativeJson.Str(entry, "route"));
        string wanted = Key(route);
        if (wanted is not ("" or "all"))
        {
            bool logo = IsJustLogo(entry);
            bool match = wanted switch
            {
                // The logo filter is the new mode only, and Created
                // keeps the legacy Logo/General screens -- never the
                // other way round.
                "logo" => logo,
                "create" => actual == "create" || actual == "general"
                    || (actual == "logo" && !logo),
                _ => actual == wanted,
            };
            if (!match) return false;
        }
        var words = (search ?? "").Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        string hay = string.Join(" ", new[]
        {
            NativeJson.Str(entry, "prompt"), NativeJson.Str(entry, "source_name"),
            NativeJson.Str(entry, "file"), NativeJson.Str(entry, "intermediate_file"),
            NativeJson.Str(entry, "model"),
            NativeJson.Str(entry, "model_key"), NativeJson.Str(entry, "output"),
            NativeJson.Str(entry, "route"), EntryLabel(entry),
            IsJustLogo(entry) ? "transparent PNG" : null,
            NativeJson.Long(entry, "seed")?.ToString(CultureInfo.InvariantCulture),
            NativeJson.SizeText(entry["native_generation_resolution"]),
            NativeJson.SizeText(entry["final_file_resolution"]),
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static List<JsonObject> Apply(IEnumerable<JsonObject> entries,
        string? search, string? route) =>
        entries.Where(e => Matches(e, search, route)).ToList();
}

/// Result-card picture height in logical units: an ultrawide is
/// not given a portrait's empty box, and a portrait is capped so
/// one card cannot own the whole results column.
public static class NativeResultCard
{
    public const int MaxCards = 60;
    public static int PictureLogicalHeight(int innerLogical, (int W, int H)? size)
    {
        if (size is not { W: > 0, H: > 0 } d) return 258;
        int natural = (int)Math.Round(Math.Max(180, innerLogical) * (double)d.H / d.W);
        return Math.Clamp(natural, 150, 380);
    }
    public static int CardsToTrim(int count) => Math.Max(0, count - MaxCards);

    /// How many restored cards launch builds up front (2.2.4):
    /// the rows the results viewport can show, plus one row of
    /// lookahead, times the columns -- never fewer than 8, never
    /// more than the pane's cap.  The rest of a restore is not
    /// skipped, only deferred: the layout reserves their grid
    /// slots, so the pane's height and scrollbar are the full
    /// restored length from the first frame, and scrolling
    /// builds the deferred cards as their slots approach.
    public static int RestoreWindowCards(int viewportHeight, int rowPitch, int cols)
    {
        if (cols < 1) cols = 1;
        if (rowPitch < 1) rowPitch = 1;
        int rows = viewportHeight <= 0 ? 2
            : (int)Math.Ceiling(viewportHeight / (double)rowPitch) + 1;
        return Math.Clamp(rows * cols, 8, MaxCards);
    }
}

/// What launch puts back in the main results pane (1.6.2):
/// normalized cards in pane order (oldest first, newest last, the
/// order a session appends in), how many records History holds in
/// all, and how many missing files were met on the way to filling
/// the pane.  Missing files older than the pane are History's to
/// label, not a launch alarm, so they are not counted here.
public sealed record NativeRestorePlan(List<JsonObject> Cards, int Total, int MissingSkipped)
{
    public string Note
    {
        get
        {
            if (Cards.Count == 0) return "";
            string images = Cards.Count == 1 ? "1 finished image" : Cards.Count + " finished images";
            string note = Cards.Count >= Total
                ? images + " restored from History."
                : "Latest " + images + " restored — History has all "
                  + Total.ToString("N0", CultureInfo.CurrentCulture) + " records.";
            if (MissingSkipped > 0)
                note += MissingSkipped == 1
                    ? " 1 missing file was skipped; its record stays in History."
                    : $" {MissingSkipped} missing files were skipped; their records stay in History.";
            return note;
        }
    }
}

/// History back into the main results pane, as pure logic.
/// panhead2016, 2026-12-16: "is it possible to keep history whenever
/// the client is opened and closed? The main results pane is blank."
/// History.json already survived; only the pane started empty.
///
/// The cap is the pane's own session cap (NativeResultCard.MaxCards),
/// so a reopened window holds exactly as many live cards as the
/// closed one ever did and 5,000 records can never mean 5,000
/// controls.  Entries arrive newest first (record_history); the
/// newest existing ones win, then the list is turned round into the
/// chronological order a session appends in.  A missing file is
/// skipped, never a fake card with a blank picture and buttons that
/// cannot work, and failures are not in History at all, so none can
/// be resurrected here.  Batch results need no special case: the
/// workers record every finished file the same way.
public static class NativeHistoryRestore
{
    public const int RestoreCap = NativeResultCard.MaxCards;

    /// Every name one result is known by: its result/history ids
    /// and its output file name.  The file name alone, not
    /// folder+name, because that is how the rest of the app already
    /// addresses a result -- output names are made unused across
    /// all of History, and /thumb, /output, the job poll's seen set
    /// and the queue's result files are all name-only.  A hand-copied
    /// same-named file in another folder therefore keeps its History
    /// record but never a second card whose preview would be the
    /// other file's.
    public static string[] IdentityKeys(JsonObject? x)
    {
        var keys = new List<string>();
        foreach (string field in new[] { "result_id", "history_id", "id" })
            if (NativeJson.Str(x, field) is { } id && id.Trim() != "")
                keys.Add("id:" + id.Trim().ToLowerInvariant());
        if (NativeJson.Str(x, "file") is { } file && file.Trim() != "")
            keys.Add("file:" + file.Trim().ToLowerInvariant());
        return keys.Distinct().ToArray();
    }

    public static bool SameResult(IEnumerable<string> a, IEnumerable<string> b) =>
        a.Intersect(b).Any();

    /// The card kind one history entry is shown as, from what the
    /// entry itself recorded: Cut out a logo told apart from the
    /// legacy Logo screen exactly as the History filter does it,
    /// the pre-unified screens as Create, and a route this window
    /// does not know as a plain Result rather than a guessed edit.
    public static string CardKind(JsonObject entry)
    {
        if (NativeHistoryFilter.IsJustLogo(entry)) return "logo";
        string route = (NativeJson.Str(entry, "route") ?? "").Trim().ToLowerInvariant();
        return route switch
        {
            "extend" or "edit" or "mask_edit" or "background" or "upscale" or "create" => route,
            "general" or "logo" => "create",
            _ => "result",
        };
    }

    // The backend's strict output name (_safe_output_name), checked
    // again here: exists=true already implies it, but a card must
    // never be built around a path whatever a record says.
    private static bool SafeOutputName(string? name) =>
        name is { Length: > 4 } && name[0] != '.'
        && name.EndsWith(".png", StringComparison.Ordinal)
        && name.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
            or >= '0' and <= '9' or '.' or '_' or '-');

    public static NativeRestorePlan Select(IEnumerable<JsonObject> entries,
        int cap = RestoreCap)
    {
        var all = entries.ToList();
        var seen = new HashSet<string>();
        var picked = new List<JsonObject>();
        int missing = 0;
        foreach (var entry in all)
        {
            if (picked.Count >= Math.Max(0, cap)) break;
            if (!SafeOutputName(NativeJson.Str(entry, "file"))) continue;
            var keys = IdentityKeys(entry);
            // Seen before the exists check, newest record first: a
            // duplicate whose newest file is gone must not let an
            // older same-named record in, because the name-addressed
            // routes would still resolve it to the missing folder.
            if (keys.Any(seen.Contains)) continue;
            foreach (string key in keys) seen.Add(key);
            if (NativeJson.Bool(entry, "exists") != true) { missing++; continue; }
            picked.Add(Normalize(entry));
        }
        // Pane order is newest first, top-left: the backend records
        // newest first (finish order), and that order stands.
        return new NativeRestorePlan(picked, all.Count, missing);
    }

    /// One history entry in the exact shape a session result card
    /// is built from, so the window reuses its one card builder:
    /// kind decided above, the record id as history_id (Delete then
    /// acts in that record's own folder), and the wallpaper state
    /// re-judged against what is on disk now -- a state cleared
    /// since the wallpaper was made must not come back claiming
    /// full-resolution data.  Everything else (file, output_dir,
    /// sizes, model, seed, companions, ids, timestamp, prompt)
    /// rides through verbatim.
    private static JsonObject Normalize(JsonObject entry)
    {
        var card = (JsonObject)entry.DeepClone();
        string kind = CardKind(entry);
        card["kind"] = kind;
        if (NativeJson.Str(entry, "id") is { Length: > 0 } id) card["history_id"] = id;
        card["wallpaper_state"] = kind != "extend" ? null
            : NativeJson.Str(entry, "generation_id") is { Length: > 0 }
                ? NativeJson.Bool(entry, "wallpaper_state_available") == true
                    ? "stored" : "cleared"
            : NativeJson.Str(entry, "wallpaper_state") == "missing" ? "missing" : "plain";
        return card;
    }

    /// The line a session card gets from its run heading instead:
    /// when it was made and what was asked for, capped.  A record
    /// with no readable timestamp simply has no date, never a
    /// guessed one.
    public static string MetaLine(JsonObject card)
    {
        string? when = null;
        try
        {
            if (DateTimeOffset.TryParse(NativeJson.Str(card, "timestamp"),
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                when = parsed.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        }
        catch { /* an edge-of-calendar record has no local date, not a crash */ }
        string prompt = NativeText.ShortPrompt(NativeHistoryFilter.PromptText(card));
        return when == null ? prompt : when + "  ·  " + prompt;
    }

    /// The stored original a restored card may compare against, if
    /// any: a 1.6.1 wallpaper whose data is still on disk.  Other
    /// tools copied no original and an upscale's generation belongs
    /// to its parent's frame, not this file's, so neither gets a
    /// Before / after button guessed for it.
    public static string? StoredOriginalId(JsonObject card) =>
        NativeJson.Str(card, "kind") == "extend"
        && NativeJson.Bool(card, "wallpaper_state_available") == true
        && NativeUpscale.IsResultId(NativeJson.Str(card, "generation_id"))
        && NativeUpscale.IsResultId(NativeJson.Str(card, "result_id"))
            ? NativeJson.Str(card, "result_id") : null;

    /// The exact rectangle from a /result-data/<id>/original answer,
    /// only when it belongs to a frame this file's own size and sits
    /// inside it.  Anything else (an older backend, a parent frame,
    /// a damaged record) is no placement at all, so the window can
    /// refuse plainly instead of comparing at a stretched guess.
    public static (int X, int Y, int W, int H)? VerifiedPlacement(
        JsonObject? original, (int W, int H)? final)
    {
        if (final is not { } frame
            || NativeJson.Size(original?["generation_final_size"]) != frame)
            return null;
        var p = NativeJson.Obj(original, "source_placement");
        if (NativeJson.Int(p, "x") is not { } x || NativeJson.Int(p, "y") is not { } y
            || NativeJson.Int(p, "width") is not { } w
            || NativeJson.Int(p, "height") is not { } h
            || x < 0 || y < 0 || w <= 0 || h <= 0
            || (long)x + w > frame.W || (long)y + h > frame.H)
            return null;
        return (x, y, w, h);
    }
}

/// Compare zoom in plain terms.  Zoom 1 is Fit, not 100%: a
/// 7680-wide file fitted into a window is nowhere near native.
/// Native zoom is where one file pixel is one screen pixel, and
/// the cap allows 200% of native for seam hunting.
public static class NativeCompareZoom
{
    public static double Native(double fitWidth, int finalWidth) =>
        fitWidth > 0 && finalWidth > 0 ? Math.Max(1, finalWidth / fitWidth) : 1;
    public static double Max(double fitWidth, int finalWidth) =>
        Math.Max(5, Native(fitWidth, finalWidth) * 2);
    public static string Label(double zoom, double fitWidth, int finalWidth)
    {
        if (zoom <= 1.001) return "Fit";
        double percent = fitWidth > 0 && finalWidth > 0
            ? zoom * fitWidth / finalWidth * 100 : zoom * 100;
        return Math.Round(percent) + "%";
    }
}

/// The full-size viewer's zoom (2.0.3), in the compare viewer's
/// terms: zoom 1 is Fit, the wheel steps it, and pan offsets are
/// control pixels relative to the fit rectangle, never positive.
/// The cap is 8x the fit size -- past that a finished file has no
/// more detail to show.  A fresh viewer always starts at Fit.
public static class NativeViewerZoom
{
    public const double Min = 1;
    public const double Max = 8;

    public static double Clamp(double zoom) => Math.Clamp(zoom, Min, Max);

    /// One wheel notch multiplies by 1.2, the compare viewer's
    /// step; fractional deltas from high-resolution wheels scale
    /// the step instead of being rounded away, so zooming is
    /// smooth rather than notchy.
    public static double Wheel(double zoom, int delta) =>
        Clamp(zoom * Math.Pow(1.2, delta / 120.0));

    /// The pan that keeps the image point under (cx, cy) exactly
    /// under it across a zoom change; back at Fit the pan is zero.
    public static (double Tx, double Ty) ZoomAt(
        double zoom, double newZoom, double fitX, double fitY,
        double tx, double ty, double cx, double cy, double fitW, double fitH)
    {
        double px = (cx - fitX - tx) / zoom, py = (cy - fitY - ty) / zoom;
        double nx = cx - fitX - px * newZoom, ny = cy - fitY - py * newZoom;
        if (newZoom <= Min) { nx = 0; ny = 0; }
        return ClampPan(nx, ny, fitW, fitH, newZoom);
    }

    /// Pan never shows past the picture's edges: at zoom z the
    /// picture is z times the fit size, so each offset lives in
    /// [fit * (1 - z), 0].
    public static (double Tx, double Ty) ClampPan(
        double tx, double ty, double fitW, double fitH, double zoom) => (
        Math.Clamp(tx, fitW * (1 - zoom), 0),
        Math.Clamp(ty, fitH * (1 - zoom), 0));

    /// Double-click: Fit goes to 100% (one file pixel per screen
    /// pixel, via the compare viewer's Native), anything zoomed
    /// goes back to Fit.
    public static double Toggle(double zoom, double nativeZoom) =>
        zoom > 1.001 ? Min : Clamp(Math.Max(1, nativeZoom));
}

/// Truthful batch counts for the queue title and Generate button.
public sealed record NativeBatchCounts(int Total, int Done, int Failed, int Waiting)
{
    public static NativeBatchCounts For(IReadOnlyList<NativeBatchItem> items) => new(
        items.Count,
        items.Count(i => i.Status == "done"),
        items.Count(i => i.Status is "failed" or "partial"),
        items.Count(i => i.Status is "queued" or "running" or "cancelled"));

    public string Title => $"Queue · {Total} photos"
        + (Done > 0 ? $" · {Done} done" : "")
        + (Failed > 0 ? $" · {Failed} failed" : "")
        + (Waiting > 0 && (Done > 0 || Failed > 0) ? $" · {Waiting} waiting" : "");
}

/// What PanGen remembers between launches, in
/// app-data\ui-state.json: the last task and settings, one prompt
/// per task and Edit mode, and where the window was.  The seed is
/// deliberately never remembered -- a restored seed would quietly make the
/// same picture again -- and no image, batch or model download is
/// in here.  A missing, old or corrupt file is simply a fresh
/// window, never an error and never a missing-model nag.
public sealed class NativeUiState
{
    public int Version { get; set; } = 1;
    public JsonObject? Settings { get; set; }
    public Dictionary<string, string> Prompts { get; set; } = new();
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool Maximized { get; set; }
    /// False only in a 1.0 ui-state file, which predates the field.
    public bool TrainingPromptDefaultMigrated { get; set; }
    public bool? Animations { get; set; }
    public bool? CompletionSound { get; set; }
    /// Auto-describe (2.2.0): null in an older file means the
    /// default, on.  The backend reads its own app-data copy
    /// (AutoDescribeStore); this field is the window's memory of
    /// the choice between launches.
    public bool? AutoDescribe { get; set; }
    /// Start with an empty prompt (2.2.5): null in an older file
    /// means the default, off -- the saved prompts restore as they
    /// always have.  The window's choice only; nothing in the
    /// backend reads it, so ui-state is its only home (unlike
    /// AutoDescribe, which the backend reads from its own file).
    public bool? StartWithEmptyPrompt { get; set; }
    /// Show explanations (2.2.7): null in an older file means
    /// the default, on -- the panel's Technical Detail block and
    /// Advanced notes read exactly as they always have until the
    /// choice is made in Settings.  The window's choice only;
    /// ui-state is its only home, like StartWithEmptyPrompt.
    public bool? ShowExplanations { get; set; }
    // A pre-removal file may carry a "BestQuality" bool.  It is
    // deliberately not a property here, so loading ignores it and
    // the next save drops it: that toggle only ever set the very
    // Model dropdown / per-task picks Settings already records
    // (model, edit_model, logo_model, create_model, null dynamic
    // defaults included), so those saved picks -- the models that
    // were really effective at close, even when the dropdown had
    // been changed after the toggle -- are the migration.  Nothing
    // is forced from the old bool, so no effective model changes.
}

public static class NativeUiStateStore
{
    public static string PathFor(string root) =>
        Path.Combine(root, "app-data", "ui-state.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// Settings with the seed removed, whatever the caller handed in.
    public static JsonObject Seedless(NativeSettings settings)
    {
        var copy = settings.Clone();
        copy.Seed = null;
        return copy.ToJson();
    }

    public static string Serialize(NativeUiState state)
    {
        if (state.Settings != null) state.Settings["seed"] = null;
        return JsonSerializer.Serialize(state, Options);
    }

    public static NativeUiState? Deserialize(string json)
    {
        try
        {
            var state = JsonSerializer.Deserialize<NativeUiState>(json, Options);
            if (state == null || state.Version != 1) return null;
            if (state.Settings != null) state.Settings["seed"] = null;
            state.Prompts = state.Prompts
                .Where(kv => NativeTasks.PromptKeys.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value ?? "");
            return state;
        }
        catch { return null; }
    }

    public static NativeUiState? Load(string root)
    {
        try
        {
            string path = PathFor(root);
            return File.Exists(path) ? Deserialize(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }

    public static void Save(string root, NativeUiState state)
    {
        try
        {
            string path = PathFor(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, Serialize(state));
            File.Move(temp, path, overwrite: true);
        }
        catch { /* remembering the window must never break the window */ }
    }
}

/// PanGen 1.2 output folder display.  The backend owns the setting
/// (app-data/output-folder.json) and every validation; this only
/// shortens a path for the composer and words the note under it.
public static class NativeOutputFolder
{
    public static string Shorten(string? path, int max = 58)
    {
        string value = (path ?? "").Trim();
        if (value.Length <= max) return value;
        // Keep the drive and the folder that matters, drop the middle.
        int tail = Math.Max(20, max - 12);
        return value[..8] + "…" + value[^tail..];
    }

    public static string Note(bool isDefault, string? error) =>
        !string.IsNullOrWhiteSpace(error)
            ? error + " Change it or reset to the default — PanGen will not quietly write somewhere else."
            : (isDefault ? "The default folder inside this PanGen install. " : "")
              + "New images go here. Changing it never moves or deletes old images; History still finds them where they were made.";

    public static string ResultFolder(string? recorded, string current, string root) =>
        !string.IsNullOrWhiteSpace(recorded) ? recorded!
        : !string.IsNullOrWhiteSpace(current) ? current
        : Path.Combine(root, "output");
}
