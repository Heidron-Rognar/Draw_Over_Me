using System;
using System.Collections.Generic;
using FlowTrace.Core.Cad;
using FlowTrace.Core.Config;
using FlowTrace.Core.Geometry;
using FlowTrace.Core.Model;
using FlowTrace.Core.Tags;

/// <summary>
/// Synthetic imported drawing (all coordinates in mm, plan):
///   - a 450-wide supply duct (paired edges) running east then elbowing north, tagged "SAD 450 x 200"
///   - a 300-wide branch duct off it (NO tag - must not be drawn)
///   - CHWS + CHWR drawn as two parallel single lines 250 apart, which the pairer merges into one
///     fake paired "duct"; tagged "CHWS 200 dia" / "CHWR 200 dia" (must draw as TWO pipes,
///     never as one centreline between them). The supply pipe elbows north.
///   - wall double-lines on layer 0, grid singles on layer 0 (must never be drawn)
///   - decoy labels "DOOR 900 x 2100" (on the wall) and "ROOM 101" (must be ignored)
/// Expected: only the tagged duct legs and the two CHW pipes are kept.
/// </summary>
internal static class Program
{
    private static int _failures;

    private static int Main()
    {
        try
        {
            return Run();
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL  unhandled exception: " + ex);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                Console.WriteLine("::error title=TagAnchoredTest-exception::" + ex.Message.Replace("\n", " ").Replace("\r", ""));
            }
            return 1;
        }
    }

    private static int Run()
    {
        List<CadCurve> curves = BuildDrawing();
        LabelSet labels = BuildLabels();
        FlowTraceConfig config = new FlowTraceConfig();
        config.Normalize();

        Check("tag-anchored mode is on by default", config.Detection.TagAnchored && config.Detection.GeometryFirst);

        LayerMatcher matcher = new LayerMatcher(config);
        List<Edge> edges = CenterlineBuilder.BuildAllEdges(curves, matcher, config);
        PairOutcome pairing = CenterlineBuilder.PairGeometryFirst(edges, config);
        CleanOutcome cleaned = RunCleaner.Clean(pairing.Runs, config, true);
        List<CadSegment> segments = cleaned.Segments;
        foreach (CadSegment seg in segments)
        {
            seg.LevelName = "Test Level";
            seg.ZMm = 3000;
        }
        Console.WriteLine("Candidates built: {0} (paired edges {1}, singles {2})",
            segments.Count, pairing.PairedEdgeCount, pairing.UnpairedEdgeCount);

        int elbows = CenterlineBuilder.JoinPairedElbows(segments, config);
        Console.WriteLine("Paired elbows joined: {0}", elbows);
        Check("mitred duct elbow centrelines joined", elbows >= 1);

        CadImportInfo import = new CadImportInfo { Transform = CadTransform.Identity(), SourcePath = "synthetic.dwg" };
        TagAnchoredResult result = TagAnchoredTracer.Apply(segments, labels, import, config);
        TagMatchSummary summary = result.Summary;
        Console.WriteLine("Tags: " + summary.Describe());
        foreach (string note in summary.Notes)
        {
            Console.WriteLine("  note: " + note);
        }

        Check("tags are usable", result.HasUsableTags);
        Check("exactly the 3 real tags applied (SAD, CHWS, CHWR)", summary.Applied == 3);
        Check("anchored seeds = 3", summary.AnchoredSeeds == 3 && result.Seeded.Count >= 3);

        SystemDetector.PropagateTagsAlongRuns(segments, config, summary);

        List<CadSegment> kept = new List<CadSegment>();
        foreach (CadSegment seg in segments)
        {
            if (seg != null && (result.Seeded.Contains(seg) || seg.HasFlag(SegmentFlags.TagPropagated)))
            {
                kept.Add(seg);
            }
        }
        Console.WriteLine("Kept {0} of {1} candidates:", kept.Count, segments.Count);
        foreach (CadSegment seg in kept)
        {
            Console.WriteLine("  {0} {1} ({2:0}..{3:0}, {4:0}..{5:0}) size={6} src={7} flags=[{8}]",
                TraceSystems.ToKey(seg.System), seg.Origin,
                seg.Start.XMm, seg.End.XMm, seg.Start.YMm, seg.End.YMm,
                seg.SizeLabel, seg.SizeSource, string.Join(", ", seg.Flags.ToArray()));
        }

        // 1. Tagged duct main drawn over at tag size.
        Check("tagged SAD duct main kept at 450x200",
            Exists(kept, s => s.System == TraceSystem.DuctSupply
                && IsHorizontal(s) && s.LengthMm > 9000
                && s.WidthMm.HasValue && Math.Abs(s.WidthMm.Value - 450) < 1
                && s.HeightMm.HasValue && Math.Abs(s.HeightMm.Value - 200) < 1
                && s.SizeSource == SizeSources.Tag));

        // 2. Duct elbow leg reached by propagation from the tagged main.
        Check("duct elbow leg propagated (450x200, flagged)",
            Exists(kept, s => s.System == TraceSystem.DuctSupply
                && IsVertical(s) && s.LengthMm > 7000
                && s.HasFlag(SegmentFlags.TagPropagated)
                && s.WidthMm.HasValue && Math.Abs(s.WidthMm.Value - 450) < 1));

        // 3. Walls on layer 0 are never drawn.
        Check("wall double-lines not drawn",
            !Exists(kept, s => IsHorizontal(s) && s.LengthMm > 5000 && MidY(s) > 800 && MidY(s) < 1100));

        // 4. Grid singles are never drawn.
        Check("grid lines not drawn",
            !Exists(kept, s => (IsVertical(s) && Math.Abs(MidX(s) - 15000) < 5)
                || (IsHorizontal(s) && Math.Abs(MidY(s) - 6000) < 5)));

        // 5./6. The CHW pair draws as two separate pipes on their own lines, not one centreline.
        Check("CHWS drawn on its own line as DN200 supply pipe",
            Exists(kept, s => s.System == TraceSystem.ChwSupply
                && IsHorizontal(s) && Math.Abs(MidY(s) + 1000) < 5 && s.LengthMm > 8000
                && s.DiameterMm.HasValue && Math.Abs(s.DiameterMm.Value - 200) < 1));
        Check("CHWR drawn on its own line as DN200 return pipe",
            Exists(kept, s => s.System == TraceSystem.ChwReturn
                && IsHorizontal(s) && Math.Abs(MidY(s) + 1250) < 5 && s.LengthMm > 8000
                && s.DiameterMm.HasValue && Math.Abs(s.DiameterMm.Value - 200) < 1));
        Check("no pipe drawn on the fake CHW centreline (y=-1125)",
            !Exists(kept, s => s.System.IsPipe() && Math.Abs(MidY(s) + 1125) < 5));

        // 7. Supply pipe elbow leg reached by propagation.
        Check("CHWS elbow leg propagated",
            Exists(kept, s => s.System == TraceSystem.ChwSupply && IsVertical(s)
                && Math.Abs(MidX(s) - 9000) < 5 && s.HasFlag(SegmentFlags.TagPropagated)));

        // 8. Untagged branch duct is not drawn.
        Check("untagged 300-wide branch duct not drawn",
            !Exists(kept, s => IsVertical(s) && Math.Abs(MidX(s) - 5000) < 5
                && s.WidthMm.HasValue && Math.Abs(s.WidthMm.Value - 300) < 1));

        // 9. Everything kept is fully sized.
        bool allSized = kept.Count > 0;
        foreach (CadSegment seg in kept)
        {
            if (!seg.HasSize)
            {
                allSized = false;
            }
        }
        Check("every kept run has a size", allSized);

        // 10. Most candidates were left alone.
        Check("most candidates left undrawn", kept.Count > 0 && kept.Count < segments.Count);

        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : _failures + " CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static bool Exists(List<CadSegment> segments, Func<CadSegment, bool> predicate)
    {
        foreach (CadSegment seg in segments)
        {
            if (predicate(seg))
            {
                return true;
            }
        }
        return false;
    }

    private static void Check(string name, bool condition)
    {
        Console.WriteLine((condition ? "PASS  " : "FAIL  ") + name);
        if (!condition)
        {
            _failures++;
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                Console.WriteLine("::error title=TagAnchoredTest::" + name);
            }
        }
    }

    private static bool IsHorizontal(CadSegment s)
    {
        return Math.Abs(s.End.YMm - s.Start.YMm) < 1.0;
    }

    private static double MidX(CadSegment s)
    {
        return (s.Start.XMm + s.End.XMm) * 0.5;
    }

    private static double MidY(CadSegment s)
    {
        return (s.Start.YMm + s.End.YMm) * 0.5;
    }

    private static bool IsVertical(CadSegment s)
    {
        return Math.Abs(s.End.XMm - s.Start.XMm) < 1.0;
    }

    private static CadCurve Curve(string layer, double x1, double y1, double x2, double y2)
    {
        return new CadCurve
        {
            Layer = layer,
            Kind = "LINE",
            Points = new List<TracePoint> { TracePoint.FromMm(x1, y1), TracePoint.FromMm(x2, y2) }
        };
    }

    private static List<CadCurve> BuildDrawing()
    {
        List<CadCurve> curves = new List<CadCurve>();

        // Supply duct main + elbow leg (paired edges, mitred corner at top-right).
        curves.Add(Curve("M-HVAC-DUCT", 0, 0, 9775, 0));
        curves.Add(Curve("M-HVAC-DUCT", 0, 450, 10450, 450));
        curves.Add(Curve("M-HVAC-DUCT", 10000, 450, 10000, 8000));
        curves.Add(Curve("M-HVAC-DUCT", 10450, 0, 10450, 8000));

        // Untagged branch duct (300 wide) heading north off the main.
        curves.Add(Curve("M-HVAC-DUCT", 4850, 450, 4850, 4000));
        curves.Add(Curve("M-HVAC-DUCT", 5150, 450, 5150, 4000));

        // CHWS / CHWR as parallel single lines 250 apart (pairer will merge them into one
        // paired run - the tags must split them back onto their own lines).
        curves.Add(Curve("M-CHW-PIPE", 0, -1000, 9000, -1000));
        curves.Add(Curve("M-CHW-PIPE", 0, -1250, 9000, -1250));
        // Return continues straight past the supply elbow.
        curves.Add(Curve("M-CHW-PIPE", 9000, -1250, 12000, -1250));
        // Supply elbows north.
        curves.Add(Curve("M-CHW-PIPE", 9000, -1000, 9000, 2000));

        // Walls on layer 0: paired lines 150 apart.
        curves.Add(Curve("0", 0, 900, 12000, 900));
        curves.Add(Curve("0", 0, 1050, 12000, 1050));
        curves.Add(Curve("0", 6000, 1050, 6000, 5000));
        curves.Add(Curve("0", 6150, 1050, 6150, 5000));

        // Grid singles on layer 0.
        curves.Add(Curve("0", 15000, -3000, 15000, 9000));
        curves.Add(Curve("0", -3000, 6000, 15000, 6000));

        return curves;
    }

    private static LabelSet BuildLabels()
    {
        LabelSet labels = new LabelSet { SourceFile = "synthetic.dwg", Kind = "dwg", Units = "mm" };
        labels.Items.Add(new LabelItem { Text = "SAD 450 x 200", XMm = 5000, YMm = 225, HeightMm = 150, RotationDeg = 0 });
        labels.Items.Add(new LabelItem { Text = "CHWS 200 dia", XMm = 3000, YMm = -1000, HeightMm = 150, RotationDeg = 0 });
        labels.Items.Add(new LabelItem { Text = "CHWR 200 dia", XMm = 3000, YMm = -1250, HeightMm = 150, RotationDeg = 0 });
        labels.Items.Add(new LabelItem { Text = "DOOR 900 x 2100", XMm = 6000, YMm = 975, HeightMm = 150, RotationDeg = 0 });
        labels.Items.Add(new LabelItem { Text = "ROOM 101", XMm = 3000, YMm = 3000, HeightMm = 150, RotationDeg = 0 });
        return labels;
    }
}
