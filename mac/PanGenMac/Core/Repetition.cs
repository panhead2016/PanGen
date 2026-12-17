namespace PanGenMac.Core;

/// Plain-background repetition check (Windows 1.6.2/1.6.3 assessment,
/// ported unchanged): a soft light band in a near-plain photo can come
/// back repeated into several soft stripes above the subject. There is
/// no honest deterministic pixel repair — the standing method is
/// generative outpaint only — so a finished wallpaper frame is measured
/// and only a narrow triple-gated failure earns one extra generative
/// attempt with a different seed; the least-banded frame is kept.
///
/// Gates, per large generated side: (1) the photo strip beside it is
/// near-plain (plain cells, low texture, no repeated bands of its own),
/// so windows/siding/doorways switch the check off; (2) the generated
/// side is soft by the same measures, so sharp architecture is never
/// second-guessed; (3) its median colour profile still repeats (see
/// PlainBackground.Bands). One soft band alone is not repetition.
///
/// The retry is silent: it is never surfaced in the UI, status, toast or
/// progress. It is recorded in the sidecar (repetition_qc) and the log,
/// because the file should say what actually ran — the user just never
/// has to watch it happen. A measurement failure reads as not flagged.
public sealed record RepetitionReading(bool Flagged, double Score,
    IReadOnlyDictionary<string, Dictionary<string, object?>> Sides)
{
    public Dictionary<string, object?> ToSidecar(int attempts, bool retried) => new()
    {
        ["flagged"] = Flagged,
        ["score"] = Score,
        ["attempts"] = attempts,
        ["retried"] = retried,
        ["sides"] = Sides.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
    };
}

public static class RepetitionQc
{
    /// Seed step for the silent retry, clear of candidate (+1) and stage
    /// (+1009) seeds. Windows REPETITION_QC_SEED_STEP.
    public const long SeedStep = 104729;

    /// Measure every generated side of a finished frame. `frame` is the
    /// composited native frame; `photo` is the original (read at
    /// placement size, never the composited frame — the feather beside
    /// the seam is part redraw and must not testify about the photo).
    public static RepetitionReading Assess(RgbImage frame, RgbImage photo, Placement p)
    {
        var sides = new Dictionary<string, Dictionary<string, object?>>();
        try
        {
            var placed = photo.ResizeLanczos(p.Size);
            int Strip20(int dim) => Math.Max(1, Geometry.Round(dim * 0.20));
            var definitions = new (string Side, Placement Region, int Dimension, RgbImage Strip)[]
            {
                ("top", new Placement(p.X, 0, p.Width, p.Y), p.Height,
                    placed.Crop(new Placement(0, 0, p.Width, Strip20(p.Height)))),
                ("bottom", new Placement(p.X, p.Bottom, p.Width, frame.H - p.Bottom), p.Height,
                    placed.Crop(new Placement(0, p.Height - Strip20(p.Height), p.Width, Strip20(p.Height)))),
                ("left", new Placement(0, p.Y, p.X, p.Height), p.Width,
                    placed.Crop(new Placement(0, 0, Strip20(p.Width), p.Height))),
                ("right", new Placement(p.Right, p.Y, frame.W - p.Right, p.Height), p.Width,
                    placed.Crop(new Placement(p.Width - Strip20(p.Width), 0, Strip20(p.Width), p.Height))),
            };
            foreach (var (side, region, dimension, strip) in definitions)
            {
                var depth = side is "top" or "bottom" ? region.Height : region.Width;
                if (depth <= 0) continue;
                var span = side is "top" or "bottom" ? region.Width : region.Height;
                var eligible = depth >= PlainBackground.MinDepthPx &&
                               depth >= PlainBackground.MinDepthFraction * dimension &&
                               span >= PlainBackground.MinSpanPx;
                var reading = new Dictionary<string, object?>
                {
                    ["depth_px"] = depth,
                    ["eligible"] = eligible,
                    ["flagged"] = false,
                    ["score"] = 0.0,
                };
                if (eligible)
                {
                    var generated = PlainBackground.Orient(frame.Crop(region), side);
                    var photoSide = PlainBackground.Orient(strip, side);
                    // Orient puts the far edge first except on the left.
                    var farAtStart = side != "left";
                    var photoBands = PlainBackground.Bands(photoSide, farAtStart);
                    var bands = PlainBackground.Bands(generated, farAtStart, corroborate: true);
                    var photoCells = PlainBackground.PlainCellFraction(photoSide);
                    var photoTexture = PlainBackground.TextureEnergy(photoSide);
                    var genCells = PlainBackground.PlainCellFraction(generated);
                    var genTexture = PlainBackground.TextureEnergy(generated);
                    var photoPlain = photoCells >= PlainBackground.PlainCellsMin &&
                                     photoTexture <= PlainBackground.TextureMax &&
                                     !photoBands.Repeated;
                    var generatedSoft = genCells >= PlainBackground.PlainCellsMin &&
                                        genTexture <= PlainBackground.TextureMax;
                    var flagged = photoPlain && generatedSoft && bands.Repeated;
                    reading["photo_plain_cells"] = Math.Round(photoCells, 3);
                    reading["photo_texture"] = Math.Round(photoTexture, 2);
                    reading["photo_repeated_bands"] = photoBands.Repeated;
                    reading["generated_plain_cells"] = Math.Round(genCells, 3);
                    reading["generated_texture"] = Math.Round(genTexture, 2);
                    reading["photo_plain"] = photoPlain;
                    reading["generated_soft"] = generatedSoft;
                    reading["channel"] = bands.Channel;
                    reading["reason"] = bands.Reason;
                    reading["pane_prominence"] = bands.PaneProminence;
                    reading["bands"] = bands.Bands.Select(b => new Dictionary<string, object?>
                    {
                        ["kind"] = b.Kind, ["at_fraction"] = b.AtFraction,
                        ["prominence"] = b.Prominence,
                    }).ToList();
                    reading["flagged"] = flagged;
                    // A busy photo's bands are the scene's business and a
                    // sharp generated side was never second-guessed;
                    // neither may steer which attempt is kept.
                    reading["score"] = photoPlain && generatedSoft ? bands.Score : 0.0;
                }
                sides[side] = reading;
            }
        }
        catch
        {
            // Measurement failure = not flagged, never an error.
            return new RepetitionReading(false, 0, sides);
        }
        return new RepetitionReading(
            sides.Values.Any(s => s["flagged"] is true),
            Math.Round(sides.Values.Sum(s => (double)s["score"]!), 1),
            sides);
    }
}
