using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// Keep creator-owned PNGs local. No third-party sprites are committed.
internal static class ZerieEnemyImport
{
    const int Cell = 100;
    const string Root = "Assets/Resources/ZerieLocal";
    static readonly string[] Actions = { "idle", "walk", "attack", "hurt", "death" };
    static readonly string[] Characters = {
        "Soldier", "Orc", "ArmoredAxeman", "KnightTemplar", "Lancer",
        "DemonA", "BloodMonsterA", "Hellhound", "Minotaur", "BlackKnightA"
    };

    [Serializable] sealed class Layout
    {
        public int[] counts;
        public int idleWidth, idleHeight, footY, contact;
        public float pivotX;
        public bool facesLeft = false;
    }

    [MenuItem("Tools/PatchNote/Import Zerie enemy ZIP")]
    static void Import()
    {
        string path = EditorUtility.OpenFilePanel("Tiny RPG Character Asset Pack 01 / 02", "", "zip");
        if (string.IsNullOrEmpty(path)) return;
        int imported = ImportPack(path);
        string sibling = Path.GetFileName(path).Contains("Pack 02")
            ? "Tiny RPG Character Asset Pack 01 v2.0 -Free Soldier&Orc.zip"
            : "Tiny RPG Character Asset Pack 02 v1.01-Free Demon_A&Blood Monster_A.zip";
        string other = Path.Combine(Path.GetDirectoryName(path), sibling);
        if (File.Exists(other) && !string.Equals(path, other, StringComparison.OrdinalIgnoreCase))
            imported += ImportPack(other);
        EditorUtility.DisplayDialog("PatchNote", "Imported " + imported +
            " characters. Restart Play Mode. Check the Console for skipped sheets.", "OK");
    }

    static int ImportPack(string path)
    {
        int imported = 0;
        using (var zip = ZipFile.OpenRead(path))
        {
            var files = zip.Entries.Where(e => e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && !e.FullName.Contains("__MACOSX") && !e.Name.StartsWith("._"))
                .Where(e => !e.FullName.ToLowerInvariant().Contains("with shadows/"))
                .OrderBy(e => Natural(e.FullName)).ToList();
            foreach (var name in Characters)
            {
                var group = files.Where(e => Character(e.FullName) == name).ToList();
                if (group.Count == 0) continue;
                try
                {
                    var rows = new List<Color32[]>[Actions.Length];
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var matches = group.Where(e => ActionOf(e.FullName, name) == Actions[i]).ToList();
                        if (matches.Count == 0) throw new InvalidDataException("Missing " + Actions[i]);
                        if (Actions[i] == "attack")
                        {
                            string take = name == "BloodMonsterA" || name == "Orc" ? "attack02" : "attack01";
                            matches = matches.OrderByDescending(e => Clean(e.Name).Contains(take)).ToList();
                        }
                        rows[i] = ReadAnimation(matches);
                    }
                    Write(name, rows);
                    imported++;
                    if (name == "Soldier")
                    {
                        var guard = group.Where(e => ActionOf(e.FullName, name) == "attack" && Clean(e.Name).Contains("attack02")).ToList();
                        if (guard.Count > 0)
                        {
                            rows[2] = ReadAnimation(guard);
                            Write("SoldierGuard", rows);
                        }
                    }
                }
                catch (Exception ex) { Debug.LogWarning("Zerie " + name + " skipped: " + ex.Message); }
            }
        }
        return imported;
    }

    static string Natural(string path) => Regex.Replace(path.ToLowerInvariant(), @"\d+", m => m.Value.PadLeft(6, '0'));
    static string Clean(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");
    static string Character(string path)
    {
        foreach (string part in path.Split('/', '\\').Reverse())
        {
            string id = Clean(Regex.Replace(part, @"\.png$", "", RegexOptions.IgnoreCase));
            if (id.Contains("armoredorc") || id.Contains("eliteorc")) return null;
            foreach (var name in Characters)
                if (Regex.IsMatch(id, "^([0-9]+)?" + name.ToLowerInvariant() +
                    "(idle|attack|walk|run|hurt|hit|damage|death|die|takehit|sprite|[0-9]|$)")) return name;
        }
        return null;
    }

    static string ActionOf(string path, string character)
    {
        foreach (string part in path.Split('/', '\\').Reverse())
        {
            // Strip the character prefix before matching a whole action (Soldier contains "die").
            string id = Clean(Regex.Replace(part, @"\.png$", "", RegexOptions.IgnoreCase));
            id = Regex.Replace(id, @"^\d+", "");
            string prefix = character.ToLowerInvariant();
            if (id.StartsWith(prefix, StringComparison.Ordinal)) id = id.Substring(prefix.Length);
            id = Regex.Replace(id, @"\d+$", "");
            switch (id)
            {
                case "hurt": case "hit": case "takehit": case "damage": return "hurt";
                case "death": case "die": return "death";
                case "idle": return "idle";
                case "walk": case "run": return "walk";
                case "attack": return "attack";
            }
        }
        return "";
    }

    static List<Color32[]> ReadAnimation(List<ZipArchiveEntry> files)
    {
        var singles = new List<Color32[]>();
        foreach (var entry in files.OrderBy(e => e.FullName.ToLowerInvariant().Contains("without") ? 0 : 1))
        {
            if (entry.Length > 8 * 1024 * 1024) continue;
            using var input = entry.Open();
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            var bytes = buffer.ToArray();
            if (bytes.Length < 24 || bytes[16] != 0 || bytes[17] != 0 || bytes[20] != 0 || bytes[21] != 0) continue;
            int w = bytes[18] * 256 + bytes[19], h = bytes[22] * 256 + bytes[23];
            if (w % Cell != 0 || h % Cell != 0 || w > 3200 || h > 3200 || w * h > 320000) continue;
            var sheet = new Texture2D(2, 2);
            try
            {
                if (!sheet.LoadImage(bytes) || sheet.width != w || sheet.height != h) continue;
                var pixels = sheet.GetPixels32();
                var frames = new List<Color32[]>();
                for (int y = h - Cell; y >= 0; y -= Cell)
                for (int x = 0; x < w; x += Cell)
                {
                    var frame = new Color32[Cell * Cell];
                    for (int j = 0; j < Cell; j++)
                        Array.Copy(pixels, (y+j)*w+x, frame, j*Cell, Cell);
                    if (frame.Any(c => c.a > 0)) frames.Add(frame);
                }
                if (frames.Count > 1) return frames;
                singles.AddRange(frames);
            }
            finally { UnityEngine.Object.DestroyImmediate(sheet); }
        }
        if (singles.Count == 0 || singles.Count > 32) throw new InvalidDataException("Expected 100px animation cells");
        return singles;
    }

    static void Write(string name, List<Color32[]>[] rows)
    {
        int width = rows.Max(r => r.Count) * Cell;
        var pixels = new Color32[width * 5 * Cell];
        for (int row = 0; row < rows.Length; row++)
        for (int frame = 0; frame < rows[row].Count; frame++)
        for (int j = 0; j < Cell; j++)
            Array.Copy(rows[row][frame], j*Cell, pixels, ((4-row)*Cell+j)*width+frame*Cell, Cell);

        int left=Cell, right=-1, bottom=Cell, top=-1;
        foreach (var frame in rows[0])
        for (int i=0; i<frame.Length; i++)
        {
            if (frame[i].a < 128) continue;
            left=Math.Min(left,i%Cell); right=Math.Max(right,i%Cell);
            bottom=Math.Min(bottom,i/Cell); top=Math.Max(top,i/Cell);
        }
        if (right < left) throw new InvalidDataException("Empty idle silhouette");
        var layout = new Layout { counts=rows.Select(r=>r.Count).ToArray(), idleWidth=right-left+1,
            idleHeight=top-bottom+1, footY=Cell-bottom,
            contact=name=="BloodMonsterA" ? 5 : name=="DemonA" ? 4 : 3, pivotX=(left+right+1)*.5f };
        Directory.CreateDirectory(Root);
        string file = Root + "/" + name;
        var atlas = new Texture2D(width, 5*Cell, TextureFormat.RGBA32, false);
        try
        {
            atlas.SetPixels32(pixels);
            atlas.Apply();
            File.WriteAllBytes(file+".png", atlas.EncodeToPNG());
        }
        finally { UnityEngine.Object.DestroyImmediate(atlas); }
        File.WriteAllText(file+"Clips.json", JsonUtility.ToJson(layout, true));
        AssetDatabase.ImportAsset(file+".png", ImportAssetOptions.ForceSynchronousImport);
        var importer = (TextureImporter)AssetImporter.GetAtPath(file+".png");
        importer.textureType=TextureImporterType.Default;
        importer.textureCompression=TextureImporterCompression.Uncompressed;
        importer.filterMode=FilterMode.Point;
        importer.mipmapEnabled=false;
        importer.npotScale=TextureImporterNPOTScale.None;
        importer.maxTextureSize=4096;
        importer.SaveAndReimport();
        AssetDatabase.ImportAsset(file+"Clips.json");
        Debug.Log("Zerie " + name + " idle/walk/attack/hurt/death: " + string.Join("/",layout.counts));
    }
}
