using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// The manager performs the real candidate discovery and owns the generated renderers.
public static class RoofCoverage
{
    public static void Run() => BatchManagerFixture.RunVisual();

    private sealed class Family
    {
        internal readonly string Name;
        internal readonly int Levels;
        internal readonly Vector3 Center;
        internal readonly int Layer;
        internal readonly float Distance;
        internal readonly bool Mixed;
        internal readonly List<MeshRenderer> Sources = new List<MeshRenderer>();
        internal Family(string name, int levels, float distance, int layer, bool mixed = false)
        {
            Name = name;
            Levels = levels;
            Distance = distance;
            Center = new Vector3(8, 3, distance);
            Layer = layer;
            Mixed = mixed;
        }
    }

    internal static void CheckMergedLods(Func<string, Vector3, Component> addPiece,
        Func<Transform, string, Vector3, int, MeshRenderer> addPanel,
        Func<Component, Transform> intactRoot, Action<Component> start, Action flush, Action advance, Action stop)
    {
        // Use one stationary perspective camera. The three distances exercise high, low and
        // culled geometry while retaining each original group's own screen-relative thresholds.
        var families = new List<Family>();
        const string multi = "fixture_submeshes";
        foreach (string name in new[] { "fixture_unknown_solid", "fixture_unknown_single", "fixture_unknown_pair", "fixture_mixed_unknown", multi })
        {
            bool mixed = families.Count == 9;
            int levels = Math.Min(2, families.Count / 3);
            foreach (float distance in new[] { 8f, 24f, 56f })
                families.Add(new Family(name, levels, mixed && distance == 24f ? 18f : distance, 10 + families.Count, mixed));
        }
        var skipped = new List<MeshRenderer>();
        var root = new GameObject("Fixture camera");
        var camera = root.AddComponent<Camera>();
        camera.enabled = false;
        camera.orthographic = false;
        camera.fieldOfView = 60f;
        camera.transform.position = new Vector3(8, 3, 0);
        camera.useOcclusionCulling = false;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        var target = new RenderTexture(256, 256, 24);
        camera.targetTexture = target;
        var before = RenderTexture.active;
        var texture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        float bias = QualitySettings.lodBias;
        int maxLod = QualitySettings.maximumLODLevel;

        byte[] Pixels(Family family)
        {
            camera.cullingMask = 1 << family.Layer;
            for (int i = 0; i < 4; i++) camera.Render();
            RenderTexture.active = target;
            texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            return texture.GetPixels32().Select(p => (byte)((p.r > 127 ? 1 : 0) | (p.g > 127 ? 2 : 0))).ToArray();
        }

        // Separate strips have disjoint vertices and distinct material slots. The near level
        // repeats one material; the far level uses the opposite order and one fewer strip.
        Mesh Strips(int count)
        {
            var vertices = new List<Vector3>();
            var mesh = new Mesh();
            for (int i = 0; i < count; i++)
            {
                float left = (float)i / count - .5f, right = (float)(i + 1) / count - .5f;
                vertices.AddRange(new[] { new Vector3(left, -.5f), new Vector3(left, .5f), new Vector3(right, .5f), new Vector3(right, -.5f) });
            }
            mesh.SetVertices(vertices);
            mesh.subMeshCount = count;
            for (int i = 0; i < count; i++)
            {
                int a = 4 * i;
                mesh.SetTriangles(new[] { a, a + 1, a + 2, a, a + 2, a + 3 }, i);
            }
            return mesh;
        }
        Mesh three = Strips(3), two = Strips(2);
        var red = new Material(Shader.Find("Custom/Piece"));
        var green = new Material(red);
        red.SetColor("_FixtureColor", Color.red);
        green.SetColor("_FixtureColor", Color.green);

        void Create(Family family, int index, string exclusion = null)
        {
            Vector3 offset = new Vector3((index % 4 - 1.5f) * 1.15f, (index / 4 - .5f) * 1.1f, 0);
            var piece = addPiece(family.Name, family.Center + offset);
            var visual = intactRoot(piece);
            var high = addPanel(visual, "arbitrary high detail name", Vector3.zero, family.Layer);
            high.transform.localScale = new Vector3(.8f, .28f, .42f);
            high.transform.localRotation = Quaternion.Euler(0, 0, 5f * index);
            var parts = new List<MeshRenderer> { high };
            if (family.Levels > 0)
            {
                var levels = new List<LOD> { new LOD(family.Levels == 1 ? .06f : .18f, new Renderer[] { high }) };
                if (family.Levels == 2)
                {
                    var low = addPanel(visual, "arbitrary low detail name", Vector3.zero, family.Layer);
                    low.transform.localScale = new Vector3(.23f, .68f, .32f);
                    low.transform.localRotation = high.transform.localRotation;
                    parts.Add(low);
                    if (family.Name == multi)
                    {
                        high.GetComponent<MeshFilter>().sharedMesh = three;
                        high.sharedMaterials = new[] { red, green, red };
                        low.GetComponent<MeshFilter>().sharedMesh = two;
                        low.sharedMaterials = new[] { green, red };
                        if (exclusion == "extra material") high.sharedMaterials = new[] { red, green, red, green };
                        if (exclusion == "missing material") low.sharedMaterials = new[] { green };
                        if (exclusion == "ineligible second material")
                            low.sharedMaterials = new[] { green, new Material(red) { renderQueue = (int)RenderQueue.Transparent } };
                        if (exclusion == "second slot override")
                        {
                            var block = new MaterialPropertyBlock();
                            block.SetFloat("_ExternalOverride", 1);
                            low.SetPropertyBlock(block, 1);
                        }
                    }
                    levels.Add(new LOD(.06f, new Renderer[] { low }));
                }
                var lod = family.Mixed
                    ? BatchManagerFixture.CreateMixedLod(piece, high, parts[1], addPanel, .18f, .06f)
                    : visual.gameObject.AddComponent<LODGroup>();
                if (!family.Mixed) lod.SetLODs(levels.ToArray());
                lod.size = 2;
                lod.localReferencePoint = Vector3.zero;
                if (exclusion == "crossfade") lod.fadeMode = LODFadeMode.CrossFade;
            }
            if (exclusion == "individual property")
            {
                var block = new MaterialPropertyBlock();
                block.SetFloat("_ExternalOverride", 1);
                parts.Last().SetPropertyBlock(block, 0);
            }
            if (exclusion == "moves") piece.gameObject.AddComponent<Rigidbody>().isKinematic = true;
            if (exclusion == "visible fragments") piece.GetType().GetField("m_autoCreateFragments").SetValue(piece, true);
            if (exclusion == "transparent")
            {
                var transparent = new Material(parts.Last().sharedMaterial) { renderQueue = (int)RenderQueue.Transparent };
                parts.Last().sharedMaterial = transparent;
            }
            if (exclusion != null && exclusion != "visible fragments") skipped.AddRange(parts);
            else family.Sources.AddRange(parts);
            start(piece);
        }

        try
        {
            QualitySettings.lodBias = 1;
            QualitySettings.maximumLODLevel = 0;
            foreach (var family in families)
                for (int i = 0; i < 8; i++) Create(family, i);
            // Each group contains the same topology and more than the minimum slots. The renderer in a
            // questionable level excludes the complete group, including its otherwise eligible high level.
            var disallowed = new[] { "crossfade", "individual property", "moves", "transparent" };
            for (int group = 0; group < disallowed.Length; group++)
            {
                var blocked = new Family(families[6].Name, 2, 128 + group * 128, 25);
                for (int i = 0; i < 8; i++) Create(blocked, i, disallowed[group]);
            }
            foreach (string invalid in new[] { "extra material", "missing material", "ineligible second material", "second slot override" })
            {
                var blocked = new Family(multi, 2, 1024 + skipped.Count * 32, 25);
                for (int i = 0; i < 8; i++) Create(blocked, i, invalid);
            }
            var fragments = new Family("fixture_visible_fragments", 2, 768, 26);
            for (int i = 0; i < 8; i++) Create(fragments, i, "visible fragments");
            var home = camera.transform.position;
            byte[] FragmentPixels(float distance)
            {
                camera.transform.position = fragments.Center - Vector3.forward * distance;
                return Pixels(fragments);
            }
            var fragmentDistances = new[] { 4f, 24f, 56f };
            var fragmentBefore = fragmentDistances.ToDictionary(distance => distance, FragmentPixels);
            camera.transform.position = home;
            var originals = families.ToDictionary(family => family, Pixels);
            foreach (var family in families)
            {
                bool shouldDraw = family.Distance < 56 || family.Levels == 0;
                int pixels = originals[family].Count(p => p != 0);
                Check(shouldDraw ? pixels > 4 : pixels == 0,
                    family.Name + " at distance " + family.Distance + " control visibility (" + pixels + " pixels)");
                if (shouldDraw && family.Name == multi)
                    Check(originals[family].Contains((byte)1) && originals[family].Contains((byte)2), "both original material passes draw visible geometry");
            }
            flush();
            Check(skipped.All(r => !r.forceRenderingOff), "instances with a material override, cross-fade or moving root remain native");
            foreach (float distance in fragmentDistances)
            {
                var actual = FragmentPixels(distance);
                Check(fragments.Sources.Where((r, i) => i % 2 == 0).All(r => r.forceRenderingOff == (distance == 4f)) &&
                    fragments.Sources.Where((r, i) => i % 2 == 1).All(r => !r.forceRenderingOff),
                    "visibility-dependent fragments batch the near LOD only");
                Check(actual.SequenceEqual(fragmentBefore[distance]), "fragment visibility tracking adds no visible pixels at " + distance);
            }
            camera.transform.position = home;
            foreach (var family in families)
            {
                byte[] expected = originals[family];
                byte[] actual = Pixels(family);
                if (family.Mixed && family.Distance == 8)
                {
                    // Exercise both ownership paths, including a distance safely inside
                    // the guarded band for every piece in the cell.
                    var previous = camera.transform.position;
                    camera.transform.position = family.Center - Vector3.forward * 2;
                    Pixels(family);
                    Check(family.Sources.All(r => r.forceRenderingOff), "near mixed geometry transferred to the proxy");
                    camera.transform.position = previous;
                    Pixels(family);
                }
                else Check(family.Sources.All(r => r.forceRenderingOff == (!family.Mixed || family.Distance == 18f)),
                    family.Name + " uses the expected proxy or native LOD at distance " + family.Distance);
                int differences = actual.Where((v, index) => v != expected[index]).Count();
                Check(differences <= 4, family.Name + " distance=" + family.Distance + " differs at " + differences + " pixels");
                Debug.Log("RoofCoverage " + family.Name + " distance=" + family.Distance + " visiblePixels=" + expected.Count(p => p != 0) + " mismatches=" + differences);
            }
            var materialFamily = families.First(f => f.Name == multi);
            var changedSource = materialFamily.Sources[1];
            var block = new MaterialPropertyBlock();
            int marker = Shader.PropertyToID("_ExternalOverride");
            block.SetFloat(marker, .75f);
            changedSource.SetPropertyBlock(block, 1);
            for (int i = 0; i < 40 && changedSource.forceRenderingOff; i++) advance();
            changedSource.GetPropertyBlock(block, 1);
            Check(materialFamily.Sources.All(r => !r.forceRenderingOff) && block.GetFloat(marker) == .75f,
                "an indexed override on the low stage restores the entire batch and retains the owner's override");
            changedSource.SetPropertyBlock(null, 1);
            flush();
            Check(materialFamily.Sources.All(r => r.forceRenderingOff), "complete batch returns when the material owner clears its override");
            changedSource.sharedMaterials = new[] { green, green };
            for (int i = 0; i < 40 && changedSource.forceRenderingOff; i++) advance();
            Check(materialFamily.Sources.All(r => !r.forceRenderingOff), "changing only the second material restores all affected sources");
            changedSource.sharedMaterials = new[] { green, red };
            flush();
            var changed = families[6].Sources[0].GetComponentInParent<LODGroup>();
            var newLevels = changed.GetLODs();
            newLevels[0].screenRelativeTransitionHeight *= .9f;
            changed.SetLODs(newLevels);
            for (int i = 0; i < 40 && families[6].Sources[0].forceRenderingOff; i++) advance();
            Check(!families[6].Sources[0].forceRenderingOff && families[1].Sources.All(r => r.forceRenderingOff),
                "external LOD edits release the affected group while keeping other cells");
            stop();
            foreach (var family in families)
            {
                Check(family.Sources.All(r => !r.forceRenderingOff), family.Name + " originals restored");
                foreach (var source in family.Sources) source.enabled = false;
                Check(!Pixels(family).Any(p => p != 0), family.Name + " has no residual geometry after disposal");
            }
            Debug.Log("ROOF_COVERAGE_PASS");
        }
        finally
        {
            QualitySettings.lodBias = bias;
            QualitySettings.maximumLODLevel = maxLod;
            RenderTexture.active = before;
            camera.targetTexture = null;
            target.Release();
            Object.DestroyImmediate(texture);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(red);
            Object.DestroyImmediate(green);
            Object.DestroyImmediate(three);
            Object.DestroyImmediate(two);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
