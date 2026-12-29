using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using NUnit.Framework;

namespace ChemLab.Tests;

/// <summary>Pictures show what is there, and repeating a run for them gives the original run.</summary>
[Parallelizable(ParallelScope.All)]
public class PictureTests
{
    string root = "";

    [OneTimeSetUp]
    public void CreateFolder() => root = Directory.CreateTempSubdirectory("chemlab-pictures-").FullName;

    [OneTimeTearDown]
    public void DeleteFolder() => Directory.Delete(root, recursive: true);

    static Recipe Few(string elements, string molecules = "", int dim = 2, string rules = "", int seed = 1) => Recipe.Parse($$"""
        {
          "name": "few", "seed": {{seed}}, "steps": 2000,
          "space": { "dim": {{dim}}, "size": [{{(dim == 2 ? "20, 20" : "10, 10, 10")}}] },
          "elements": { {{elements}} },
          "molecules": [ {{molecules}} ],
          "rules": [ {{rules}} ],
          "output": { "metricsEvery": 500, "snapshotEvery": 1000 }
        }
        """);

    static Recipe Reacting(int seed = 1) => Few("""
        "A": { "count": 60, "color": "#ff0000" }, "B": { "count": 60, "color": "#0000ff" }
        """, rules: "\"A0 + B0 -> A1-B1 @0.2\", \"A1-B1 -> A0 + B0 @0.002\"", seed: seed);

    static int Brightness((byte r, byte g, byte b) p) => p.r + p.g + p.b;

    // ---------------------------------------------------------------- images

    /// <summary>Reads the simple kind of PNG file that chemlab writes.</summary>
    static Image ReadPng(byte[] file)
    {
        Assert.That(file.Take(8), Is.EqualTo(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        Image? image = null;
        using var packed = new MemoryStream();
        for (int at = 8; at < file.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            string type = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
            var data = file.AsSpan(at + 8, length);
            if (type == "IHDR")
            {
                image = new Image(BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]));
                Assert.That(data[8..].ToArray(), Is.EqualTo(new byte[] { 8, 2, 0, 0, 0 }));
            }
            if (type == "IDAT") packed.Write(data);
            // The checksum of the empty last chunk is the same in every PNG file.
            if (type == "IEND") Assert.That(BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8)), Is.EqualTo(0xAE426082));
            at += 12 + length;
        }
        packed.Position = 0;
        using var unpacked = new ZLibStream(packed, CompressionMode.Decompress);
        int stride = image!.Width * 3;
        for (int y = 0; y < image.Height; y++)
        {
            Assert.That(unpacked.ReadByte(), Is.EqualTo(2), "rows store the difference to the row above");
            var row = image.Pixels.AsSpan(y * stride, stride);
            unpacked.ReadExactly(row);
            if (y > 0) for (int i = 0; i < stride; i++) row[i] += image.Pixels[(y - 1) * stride + i];
        }
        Assert.That(unpacked.ReadByte(), Is.EqualTo(-1), "nothing may follow");
        return image;
    }

    [Test]
    public void PngFilesContainThePicture()
    {
        var image = new Image(31, 17);
        new Random(1).NextBytes(image.Pixels);
        using var stream = new MemoryStream();
        image.WritePng(stream);
        Assert.That(ReadPng(stream.ToArray()).Pixels, Is.EqualTo(image.Pixels));
    }

    [Test]
    public void LabelsStayInsideThePicture()
    {
        var image = new Image(40, 20);
        image.Label("much too long for this picture", 30, 12, 2);
        image.Label("x", -5, -5, 3);
        Assert.That(image.Pixels, Has.Some.EqualTo(225));
    }

    [Test]
    public void EveryPrintableCharacterHasItsOwnShape()
    {
        string Shape(char c) => string.Concat(Enumerable.Range(0, 5 * Font.Height).Select(i => Font.IsSet(c, i % 5, i / 5) ? '#' : '.'));
        var shapes = Enumerable.Range('!', '~' - '!' + 1).Select(c => Shape((char)c)).ToList();
        Assert.That(shapes, Is.Unique);
        Assert.That(shapes, Has.None.EqualTo(Shape(' ')));
    }

    // ---------------------------------------------------------------- drawing

    [Test]
    public void AtomsAppearWhereTheyAreInTheirOwnColour()
    {
        using var e = new Engine(Few("""
            "A": { "count": 3, "color": "#ff0000", "maxBonds": 1 }, "B": { "count": 3, "color": "#0000ff" }
            """, rules: "\"A0 -> A1 @1\", \"B0 -> B1 @1\""), 1); // changed atoms are drawn at full size and brightness
        e.Run(50);
        var image = new Renderer().Draw(new Scene(e), new View { Width = 400, Height = 400 });
        for (int i = 0; i < e.AtomCount; i++)
        {
            var p = e.Position(i) * 20; // 400 pixels for a box of 20; the picture has its origin at the top
            var (r, _, b) = image[Math.Clamp((int)p.X, 0, 399), Math.Clamp((int)(400 - p.Y), 0, 399)];
            Assert.That(e.ElementOf(i) == 0 ? r - b : b - r, Is.GreaterThan(100), $"atom {i} at {p}");
        }
    }

    [Test]
    public void ACentredAtomIsInTheMiddleAndRepeatsAcrossTheEdge([Values(1f, 3f)] float zoom)
    {
        using var e = new Engine(Few("""
            "A": { "count": 1, "color": "#ffffff" }
            """, rules: "\"A0 -> A1 @1\""), 1);
        e.Run(50);
        var renderer = new Renderer();
        var middle = renderer.Draw(new Scene(e), new View { Width = 200, Height = 200, Centre = e.Position(0), Zoom = zoom });
        int radius = (int)(0.45f * 10 * zoom);
        Assert.That(Brightness(middle[100, 100]), Is.GreaterThan(400));
        Assert.That(Brightness(middle[100 + radius + 3, 100]), Is.LessThan(150));
        var edge = renderer.Draw(new Scene(e), new View { Width = 200, Height = 200, Centre = e.Position(0) + new Vector3(10, 0, 0) }); // half a box away
        Assert.That(Brightness(edge[1, 100]), Is.GreaterThan(200));
        Assert.That(Brightness(edge[198, 100]), Is.GreaterThan(200));
        Assert.That(Brightness(edge[100, 100]), Is.LessThan(150));
    }

    [Test]
    public void UnusedAtomsCanBeHidden()
    {
        using var e = new Engine(Few("\"A\": { \"count\": 50 }"), 1);
        var renderer = new Renderer();
        Image Draw(float size) => renderer.Draw(new Scene(e), new View { Width = 200, Height = 200, UnusedSize = size });
        int Brightest(Image image) => Enumerable.Range(0, 200 * 200).Max(i => Brightness(image[i % 200, i / 200]));
        Assert.That(Brightest(Draw(0)), Is.LessThan(120));
        Assert.That(Brightest(Draw(0.6f)), Is.GreaterThan(200));
    }

    [Test]
    public void TheWholeBoxIsVisibleFromEverySide([Values(4, 16)] int shapeOfPicture, [Values(0f, 20f, 60f)] float pitch)
    {
        using var e = new Engine(Few("\"A\": { \"count\": 1 }", dim: 3), 1);
        int width = 100 * shapeOfPicture / 4, height = 90;
        var renderer = new Renderer();
        for (int yaw = 0; yaw < 360; yaw += 40)
        {
            var image = renderer.Draw(new Scene(e), new View { Width = width, Height = height, UnusedSize = 0, Yaw = yaw, Pitch = pitch });
            // The frame of the box is brighter than the background, which is darkest at the border of the picture.
            for (int x = 0; x < width; x++) Assert.That(Math.Max(Brightness(image[x, 0]), Brightness(image[x, height - 1])), Is.LessThan(100), $"yaw {yaw}, column {x}");
            for (int y = 0; y < height; y++) Assert.That(Math.Max(Brightness(image[0, y]), Brightness(image[width - 1, y])), Is.LessThan(100), $"yaw {yaw}, row {y}");
            Assert.That(Enumerable.Range(0, width * height).Count(i => Brightness(image[i % width, i / width]) > 110), Is.GreaterThan(50), "the frame is drawn");
        }
    }

    [Test]
    public void NearerAtomsCoverFartherOnes()
    {
        using var e = new Engine(Few("""
            "A": { "color": "#ff0000" }, "B": { "color": "#0000ff" }
            """, """{ "structure": "A0-B0", "count": 1 }""", dim: 3), 1);
        int a = e.ElementOf(0) == 0 ? 0 : 1;
        var toB = e.Position(1 - a) - e.Position(a);
        for (int d = 0; d < 3; d++) toB[d] -= 10 * MathF.Round(toB[d] / 10);
        // Turn the box so that the bond points straight at the viewer or away: undo its direction with yaw and pitch.
        float yaw = -MathF.Atan2(toB.X, toB.Z), pitch = MathF.Atan2(toB.Y, MathF.Sqrt(toB.X * toB.X + toB.Z * toB.Z));
        var view = new View { Width = 200, Height = 200, Centre = e.Position(a) + toB / 2, Zoom = 3, Yaw = float.RadiansToDegrees(yaw), Pitch = float.RadiansToDegrees(pitch) };
        var front = new Renderer().Draw(new Scene(e), view)[100, 100];
        var back = new Renderer().Draw(new Scene(e), view with { Yaw = view.Yaw + 180, Pitch = -view.Pitch })[100, 100];
        Assert.That(front.b - front.r, Is.GreaterThan(80), "B is in front");
        Assert.That(back.r - back.b, Is.GreaterThan(80), "A is in front");
    }

    [Test]
    public void PicturesDoNotDependOnWhatWasDrawnBefore()
    {
        using var e = new Engine(Reacting(), 1);
        e.Run(500);
        var scene = new Scene(e);
        var used = new Renderer();
        used.Draw(scene, new View { Width = 640, Height = 300, Zoom = 2 });
        var view = new View { Width = 320, Height = 320 };
        Assert.That(used.Draw(scene, view).Pixels, Is.EqualTo(new Renderer().Draw(scene, view).Pixels));
    }

    [Test]
    public void ColoursFollowMoleculesAndSpecies()
    {
        using var e = new Engine(Few("""
            "A": { "count": 5 }, "B": {}
            """, """{ "structure": "A1-B1", "count": 30 }, { "structure": "B1-B1", "count": 30 }"""), 1);
        Dictionary<int, Vector3> Colours(ColorBy by)
        {
            var scene = new Scene(e, by);
            return Enumerable.Range(0, e.AtomCount).ToDictionary(e.Id, i => scene.Color[i]);
        }
        var molecule = Colours(ColorBy.Molecule);
        var species = Colours(ColorBy.Species);
        e.Run(300); // changes the order of the atoms
        Assert.That(Colours(ColorBy.Molecule), Is.EqualTo(molecule));
        Assert.That(Colours(ColorBy.Species), Is.EqualTo(species));
        Assert.That(molecule.Values.Distinct().Count(), Is.EqualTo(61), "60 molecules and one colour for free atoms");
        Assert.That(species.Values.Distinct().Count(), Is.EqualTo(3));
    }

    [Test]
    public void TheFollowedCentreIgnoresTheEdgeOfTheBox()
    {
        using var e = new Engine(Few("\"A\": { \"maxBonds\": 2 }", """{ "structure": "A0-A0-A0-A0-A0-A0", "count": 6 }"""), 1);
        for (int k = 0; k < 5; k++)
        {
            e.Run(200);
            for (int id = 0; id < e.AtomCount; id += 6)
            {
                var scene = new Scene(e, follow: id);
                var members = Enumerable.Range(0, e.AtomCount).Where(i => e.Id(i) / 6 == id / 6).ToList();
                var offsets = members.Select(i => scene.Offset(scene.Target!.Value, e.Position(i))).ToList();
                Assert.That(offsets.Aggregate(Vector3.Zero, (a, b) => a + b).Length(), Is.LessThan(0.001));
                Assert.That(offsets.Max(o => o.Length()), Is.LessThan(5));
            }
        }
    }

    [Test]
    public void PictureSizesAreEvenAndHaveTheShapeOfTheBox()
    {
        Assert.That(View.FitSize(new(100, 100, 0), 1080), Is.EqualTo((1080, 1080)));
        Assert.That(View.FitSize(new(160, 90, 0), 1080), Is.EqualTo((1080, 608)));
        Assert.That(View.FitSize(new(50, 100, 0), 1080), Is.EqualTo((540, 1080)));
        Assert.That(View.FitSize(new(20, 20, 20), 1080), Is.EqualTo((1080, 810)));
    }

    [Test]
    public void SheetsHaveOneCellPerPicture([Values(1, 5, 12)] int count)
    {
        using var e = new Engine(Reacting(), 1);
        var sheet = new Sheet(count);
        for (int i = 0; i < count; i++) sheet.Add(new Scene(e), new View());
        var image = sheet.Compose();
        Assert.That(image.Width, Is.InRange(1850, 1920));
        Assert.That(image.Height, Is.InRange(count == 1 ? 1850 : 900, 1920));
    }

    // ---------------------------------------------------------------- repeating a run

    static Dictionary<int, (Vector3, int)> Atoms(Engine e) => Enumerable.Range(0, e.AtomCount).ToDictionary(e.Id, i => (e.Position(i), e.StateOf(i)));

    [Test]
    public void ReplayShowsTheOriginalRun()
    {
        var recipe = Reacting();
        var folder = RunFolder.Create(Path.Combine(root, "replay"), recipe, replace: false);
        folder.Start(recipe, 1);
        long[] steps = [0, 1, 700, 1000, 1001, 1999, 2000]; // snapshots exist for 1000 and 2000
        using var original = new Engine(recipe, 1);
        var seen = new List<long>();
        foreach (var e in folder.Replay(recipe, steps, 2, () => Assert.Fail("nothing was changed")))
        {
            original.Run(e.Step - original.Step);
            Assert.That(Atoms(e), Is.EqualTo(Atoms(original)));
            seen.Add(e.Step);
        }
        Assert.That(seen, Is.EqualTo(steps));
        Assert.That(folder.Replay(recipe, [1500], 1).Select(e => e.Step), Is.EqualTo(new[] { 1500 }));
    }

    [Test]
    public void ReplayNoticesAChangedRecipe()
    {
        var recipe = Reacting();
        var folder = RunFolder.Create(Path.Combine(root, "changed"), recipe, replace: false);
        folder.Start(recipe, 1);
        int warnings = 0;
        foreach (var _ in folder.Replay(Reacting(seed: 2), [0, 1000, 2000], 1, () => warnings++)) { }
        Assert.That(warnings, Is.EqualTo(2), "each part between two snapshots takes a different course");
    }

    [Test]
    public void LookingAtARunDoesNotChangeIt()
    {
        var recipe = Reacting();
        var plain = RunFolder.Create(Path.Combine(root, "plain"), recipe, replace: false);
        var watched = RunFolder.Create(Path.Combine(root, "watched"), recipe, replace: false);
        plain.Start(recipe, 1);
        var steps = Visits.Spread(0, recipe.Steps, 7);
        var seen = new List<long>();
        watched.Start(recipe, 1, visits: new Visits(steps, e => seen.Add(e.Step)));
        Assert.That(seen, Is.EqualTo(steps));
        foreach (string file in new[] { "metrics.csv", "species.csv", Path.Combine("snapshots", "step_000000002000.snap") })
            Assert.That(File.ReadAllBytes(watched.File(file)), Is.EqualTo(File.ReadAllBytes(plain.File(file))), file);

        seen.Clear();
        watched.Resume(recipe, 1000, 1, visits: (first, last) => new Visits(Visits.Spread(first, last, 3), e => seen.Add(e.Step)));
        Assert.That(seen, Is.EqualTo(new[] { 2000, 2500, 3000 }));
    }

    [Test]
    public void SpreadIncludesBothEnds()
    {
        Assert.That(Visits.Spread(0, 100, 5), Is.EqualTo(new[] { 0, 25, 50, 75, 100 }));
        Assert.That(Visits.Spread(0, 2, 12), Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(Visits.Spread(7, 7, 12), Is.EqualTo(new[] { 7 }));
        Assert.That(Visits.Spread(0, 100, 1), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void ReplacingARunDeletesItsPicturesOnly()
    {
        var recipe = Reacting();
        var folder = RunFolder.Create(Path.Combine(root, "replace"), recipe, replace: false);
        Directory.CreateDirectory(folder.File("frames"));
        string[] ours = ["sheet.png", "video.mp4", "frames/step_000000000000.png"], others = ["notes.txt", "frames/favourite.png"];
        foreach (string f in ours.Concat(others)) File.WriteAllText(folder.File(f), "");
        RunFolder.Create(folder.Path, recipe, replace: true);
        foreach (string f in ours) Assert.That(File.Exists(folder.File(f)), Is.False, f);
        foreach (string f in others) Assert.That(File.Exists(folder.File(f)), f);
    }

    // ---------------------------------------------------------------- video

    static bool HasFfmpeg()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-version") { RedirectStandardOutput = true })!;
            p.StandardOutput.ReadToEnd();
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    [Test]
    public void VideosShowThePicturesInOrder()
    {
        if (!HasFfmpeg()) Assert.Ignore("ffmpeg is not installed");
        string path = Path.Combine(root, "test.mp4");
        (byte, byte, byte)[] colours = [(200, 30, 30), (30, 160, 30), (40, 40, 220)];
        using (var video = new VideoWriter(path, 64, 48, 10))
        {
            foreach (var (r, g, b) in colours)
            {
                var image = new Image(64, 48);
                image.Fill(r, g, b);
                video.Add(image);
            }
            video.Finish();
        }
        using var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", ["-v", "error", "-i", path, "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]) { RedirectStandardOutput = true })!;
        using var pixels = new MemoryStream();
        ffmpeg.StandardOutput.BaseStream.CopyTo(pixels);
        Assert.That(pixels.Length, Is.EqualTo(3 * 64 * 48 * 3));
        for (int i = 0; i < 3; i++)
        {
            var p = pixels.ToArray().AsSpan(i * 64 * 48 * 3 + (24 * 64 + 32) * 3, 3);
            var (r, g, b) = colours[i];
            Assert.That(Math.Abs(p[0] - r) + Math.Abs(p[1] - g) + Math.Abs(p[2] - b), Is.LessThan(20), $"picture {i}: {p[0]} {p[1]} {p[2]}");
        }
    }

    [Test]
    public void AnUnfinishedVideoLeavesNothingBehind()
    {
        if (!HasFfmpeg()) Assert.Ignore("ffmpeg is not installed");
        string path = Path.Combine(root, "unfinished.mp4");
        using (var video = new VideoWriter(path, 64, 48, 10)) video.Add(new Image(64, 48));
        Assert.That(Directory.GetFiles(root, "unfinished*"), Is.Empty);
        Assert.Throws<RecipeException>(() => new VideoWriter(path, 63, 48, 10));
    }
}
