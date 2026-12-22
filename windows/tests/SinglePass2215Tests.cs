// PanGen 2.2.15 checks: Qwen v2 gets a single-pass trial mode.
//
// ausboss's published recipe for the v2 outpaint LoRA is one
// pass at about 1-2 MP with the whole target frame in view;
// the default route instead stages its passes inside the
// LoRA's training rules, each pass seeing a strip of the frame
// plus the picture so far.  2.2.15 adds the recipe as a trial
// mode of the same engine: its own selector entry on the same
// pack, variant and prompt route, ONE whole-frame pass on the
// route's usual working canvas, the finished frame AI-upscaled
// (Remacri) to the requested size, and the original composited
// back through the same seam/grain finish.  The backend
// behaviour is pinned by the Python suite; what the C# side
// pins is the version identity, the mocked updater scenario,
// and the backend's own wiring, read from the shipped source:
// the def, its place in the order behind the unchanged
// default, the dispatch branch ahead of the staged call, and
// a single-pass body that never reaches the staging loop.
using System;
using System.IO;
using LocalGenerator;

public static class SinglePass2215Tests
{
    public static void Run(Action<bool, string> Check)
    {
        Check(Logic.Version == "2.2.15", "2.2.15: version is 2.2.15");

        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "windows", "NativeApp.cs"))
               && Directory.GetParent(repo) != null)
            repo = Directory.GetParent(repo)!.FullName;
        string backend = File.ReadAllText(
            Path.Combine(repo, "app", "wallpaper_app.py"));

        // The def: its own entry, trial label, the route field,
        // and the same pack toggle as the default route.
        int defAt = backend.IndexOf("\"qwen_v2_single_pass\": {",
                                    StringComparison.Ordinal);
        Check(defAt >= 0
              && backend.Contains("\"qwen_route\": \"single_pass\"")
              && backend.Contains("Qwen v2 \\u00b7 Single pass (trial)"),
              "2.2.15: the single-pass def exists with its trial label and route field");
        // Inside the model defs, the route field appears exactly
        // once: no staged def carries it, so no staged job can
        // be dispatched here.  (The generator's own info and
        // state records repeat it, outside the defs.)
        int defsAt = backend.IndexOf("WALLPAPER_MODEL_DEFS",
                                     StringComparison.Ordinal);
        int orderAt = backend.IndexOf("WALLPAPER_MODEL_ORDER",
                                      StringComparison.Ordinal);
        string defs = (defsAt >= 0 && orderAt > defsAt)
            ? backend.Substring(defsAt, orderAt - defsAt) : "";
        Check(defs.Length > 0
              && defs.IndexOf("\"qwen_route\": \"single_pass\"",
                              StringComparison.Ordinal)
              == defs.LastIndexOf("\"qwen_route\": \"single_pass\"",
                                  StringComparison.Ordinal)
              && defs.IndexOf("\"qwen_route\": \"single_pass\"",
                              StringComparison.Ordinal) >= 0,
              "2.2.15: only the single-pass def carries the route field");

        // The order: directly behind the unchanged default.
        Check(backend.Contains(
                  "\"16gb\": (\"qwen_v2_training_prompt\", \"qwen_v2_single_pass\","),
              "2.2.15: the trial sits behind the default in the 16GB order");
        Check(backend.Contains(
                  "DEFAULT_WALLPAPER_MODEL = {\"16gb\": \"qwen_v2_training_prompt\""),
              "2.2.15: the default does not move");

        // The dispatch: the route branch runs the single-pass
        // generator, ahead of the staged call, and the
        // single-pass body itself never reaches the staging
        // loop -- it plans one stage, runs the Remacri delivery
        // upscale and finishes through the shared composite.
        int dispatchAt = backend.IndexOf(
            "model.get(\"qwen_route\") == \"single_pass\"",
            StringComparison.Ordinal);
        int stagedCallAt = backend.IndexOf(
            "return generate_qwen_one(", StringComparison.Ordinal);
        Check(dispatchAt >= 0 && stagedCallAt > dispatchAt
              && backend.Contains("return generate_qwen_single_one("),
              "2.2.15: the worker dispatches the route field to the single-pass generator");
        int bodyAt = backend.IndexOf("def generate_qwen_single_one(",
                                     StringComparison.Ordinal);
        int bodyEnd = backend.IndexOf("def generate_qwen_one(",
                                      StringComparison.Ordinal);
        string body = (bodyAt >= 0 && bodyEnd > bodyAt)
            ? backend.Substring(bodyAt, bodyEnd - bodyAt) : "";
        Check(body.Length > 0
              && !body.Contains("_generate_qwen_once")
              && !body.Contains("generate_qwen_one(")
              && body.Contains("stages=1")
              && body.Contains("render_upscale_layer(")
              && body.Contains("upscale_model_def(\"remacri\")")
              && body.Contains("_qwen_composite_stage("),
              "2.2.15: one planned stage, Remacri upscale, shared composite, no staging loop");

        // The mocked updater offers this release to the one
        // before it (the scenario itself runs in UpdateTests).
        string updates = File.ReadAllText(
            Path.Combine(repo, "windows", "tests", "UpdateTests.cs"));
        Check(updates.Contains("ReleaseJson(tag: \"v2.2.15\"")
              && updates.Contains("current: \"2.2.14\""),
              "2.2.15: the mocked updater scenario offers 2.2.15 to a 2.2.14 install");
    }
}
