using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;
using DeadlockPlayground.Importer;
using DeadlockPlayground.Materials;
using DeadlockPlayground.Workspace;

namespace DeadlockPlayground.Tests
{
    /// <summary>
    /// Headless verification suite for FBX White-Texture Fixes & Recovery Pipeline:
    /// 1. Binary FBX 7400 embedded PNG extraction (Video.Content) & material binding.
    /// 2. Binary FBX 7500 (64-bit headers) LayeredTexture + Maya|baseColor + absolute .psd path -> nested .png resolution.
    /// 3. ASCII FBX + renamed *.fbm folder + .bmp decoding + DCC prefix stripping + "face_mask_albedo" non-color guard.
    /// 4. Honest unresolved-missing-albedo flagging + ExpectedTextureHint + Locate Textures Folder & Manual Assign recovery.
    /// 5. .dpp Workspace staging (nested textures, renamed *.fbm, portable relative assigned_textures/ overrides).
    /// </summary>
    public partial class FbxTextureImportVerificationTest : SceneTree
    {
        private int _passed;
        private int _failed;

        private void Check(bool condition, string label)
        {
            if (condition)
            {
                _passed++;
                GD.Print($"  [PASS] {label}");
            }
            else
            {
                _failed++;
                GD.PrintErr($"  [FAIL] {label}");
            }
        }

        public override void _Initialize()
        {
            GD.Print("=== FbxTextureImportVerificationTest START ===");
            string tempRoot = Path.Combine(Path.GetTempPath(), $"dp_fbx_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            try
            {
                RunTest1_Binary7400EmbeddedPng(tempRoot);
                RunTest2_Binary7500LayeredMayaPsdToNestedPng(tempRoot);
                RunTest3_AsciiFbxRenamedFbmBmpAndFuzzyMatching(tempRoot);
                RunTest4_UnresolvedFlagAndRecoveryOverrides(tempRoot);
                RunTest5_WorkspaceDppStagingRoundTrip(tempRoot);
                RunTest6_DdsDecodingAndSingleTextureFallback(tempRoot);
            }
            catch (Exception ex)
            {
                _failed++;
                GD.PrintErr($"[EXCEPTION] {ex}");
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
            }

            GD.Print($"=== FbxTextureImportVerificationTest DONE: {_passed} passed, {_failed} failed ===");
            Quit(_failed == 0 ? 0 : 1);
        }

        private static byte[] MakeSolidPngBytes(Color c, int size = 8)
        {
            var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
            img.Fill(c);
            return img.SavePngToBuffer();
        }

        private static void WriteSolidPng(string path, Color c, int size = 8)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, MakeSolidPngBytes(c, size));
        }

        private static void WriteSolidBmp(string path, byte r, byte g, byte b)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Minimal valid 2x2 24-bit uncompressed BMP (row stride padded to 8 bytes)
            byte[] bmp = new byte[54 + 16];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
            BitConverter.GetBytes(54).CopyTo(bmp, 10);
            BitConverter.GetBytes(40).CopyTo(bmp, 14); // DIB header size
            BitConverter.GetBytes(2).CopyTo(bmp, 18);  // width
            BitConverter.GetBytes(2).CopyTo(bmp, 22);  // height
            BitConverter.GetBytes((short)1).CopyTo(bmp, 26); // planes
            BitConverter.GetBytes((short)24).CopyTo(bmp, 28); // bpp
            BitConverter.GetBytes(16).CopyTo(bmp, 34); // image size
            for (int row = 0; row < 2; row++)
            {
                int off = 54 + row * 8;
                for (int col = 0; col < 2; col++)
                {
                    bmp[off + col * 3 + 0] = b;
                    bmp[off + col * 3 + 1] = g;
                    bmp[off + col * 3 + 2] = r;
                }
            }
            File.WriteAllBytes(path, bmp);
        }

        private static Node3D MakeDummyScene(string fbxPath, string meshName, string matName, StandardMaterial3D mat)
        {
            var root = new Node3D { Name = "ImportedFbxRoot" };
            root.SetMeta("ImportedSourceFilePath", fbxPath);
            root.SetMeta("ImportedSourceBaseDir", Path.GetDirectoryName(fbxPath) ?? "");
            mat.ResourceName = matName;
            var box = new BoxMesh();
            box.SurfaceSetMaterial(0, mat);
            var mi = new MeshInstance3D { Name = meshName, Mesh = box };
            root.AddChild(mi);
            return root;
        }

        private static Color SampleCenterPixel(Texture2D tex)
        {
            var img = tex?.GetImage();
            if (img == null || img.IsEmpty()) return Colors.Black;
            return img.GetPixel(img.GetWidth() / 2, img.GetHeight() / 2);
        }

        // =========================================================================
        // Minimal Binary FBX Writer (supports both 32-bit v7400 and 64-bit v7500)
        // =========================================================================
        private sealed class BinFbxNode
        {
            public string Name;
            public List<(char Type, object Value)> Props = new();
            public List<BinFbxNode> Children = new();
            public BinFbxNode(string name) { Name = name; }
            public BinFbxNode Prop(char t, object v) { Props.Add((t, v)); return this; }
            public BinFbxNode Child(BinFbxNode c) { Children.Add(c); return this; }
        }

        private static void WriteBinaryFbx(string path, uint version, params BinFbxNode[] topNodes)
        {
            bool is64 = version >= 7500;
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            bw.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0"));
            bw.Write((byte)0x1A);
            bw.Write((byte)0x00);
            bw.Write(version);

            void WriteNode(BinFbxNode n)
            {
                long headerPos = ms.Position;
                if (is64) { bw.Write(0UL); bw.Write((ulong)n.Props.Count); bw.Write(0UL); }
                else { bw.Write(0U); bw.Write((uint)n.Props.Count); bw.Write(0U); }
                byte[] nameBytes = Encoding.ASCII.GetBytes(n.Name);
                bw.Write((byte)nameBytes.Length);
                bw.Write(nameBytes);

                long propStart = ms.Position;
                foreach (var (t, v) in n.Props)
                {
                    bw.Write((byte)t);
                    switch (t)
                    {
                        case 'L': bw.Write(Convert.ToInt64(v)); break;
                        case 'I': bw.Write(Convert.ToInt32(v)); break;
                        case 'D': bw.Write(Convert.ToDouble(v)); break;
                        case 'S':
                        {
                            byte[] sb = Encoding.UTF8.GetBytes((string)v);
                            bw.Write((uint)sb.Length);
                            bw.Write(sb);
                            break;
                        }
                        case 'R':
                        {
                            byte[] rb = (byte[])v;
                            bw.Write((uint)rb.Length);
                            bw.Write(rb);
                            break;
                        }
                    }
                }
                long propLen = ms.Position - propStart;

                if (n.Children.Count > 0)
                {
                    foreach (var ch in n.Children) WriteNode(ch);
                    bw.Write(new byte[is64 ? 25 : 13]);
                }

                long endPos = ms.Position;
                ms.Position = headerPos;
                if (is64) { bw.Write((ulong)endPos); bw.Write((ulong)n.Props.Count); bw.Write((ulong)propLen); }
                else { bw.Write((uint)endPos); bw.Write((uint)n.Props.Count); bw.Write((uint)propLen); }
                ms.Position = endPos;
            }

            foreach (var tn in topNodes) WriteNode(tn);
            bw.Write(new byte[is64 ? 25 : 13]);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ms.ToArray());
        }

        private void RunTest1_Binary7400EmbeddedPng(string tempRoot)
        {
            GD.Print("[TEST 1] Binary FBX 7400 Embedded Video.Content PNG Recovery");
            string dir = Path.Combine(tempRoot, "t1_bin7400");
            string fbxPath = Path.Combine(dir, "embedded_hero.fbx");
            byte[] redPng = MakeSolidPngBytes(new Color(0.88f, 0.14f, 0.18f, 1f));

            var objects = new BinFbxNode("Objects")
                .Child(new BinFbxNode("Material").Prop('L', 100L).Prop('S', "lambert1\0\x01Material").Prop('S', ""))
                .Child(new BinFbxNode("Texture").Prop('L', 200L).Prop('S', "Tex_Body\0\x01Texture").Prop('S', "")
                    .Child(new BinFbxNode("RelativeFilename").Prop('S', "missing_on_disk_body.png")))
                .Child(new BinFbxNode("Video").Prop('L', 300L).Prop('S', "Vid_Body\0\x01Video").Prop('S', "Clip")
                    .Child(new BinFbxNode("FileName").Prop('S', @"C:\Artist\missing_on_disk_body.png"))
                    .Child(new BinFbxNode("Content").Prop('R', redPng)));

            var conns = new BinFbxNode("Connections")
                .Child(new BinFbxNode("C").Prop('S', "OO").Prop('L', 300L).Prop('L', 200L))
                .Child(new BinFbxNode("C").Prop('S', "OP").Prop('L', 200L).Prop('L', 100L).Prop('S', "DiffuseColor"));

            WriteBinaryFbx(fbxPath, 7400, objects, conns);

            var manifest = FbxTextureManifestParser.TryParse(fbxPath);
            Check(manifest != null && manifest.IsBinary && manifest.BinaryVersion == 7400, "Parsed binary FBX 7400 manifest");
            var matEntry = manifest?.FindMaterial("lambert1");
            Check(matEntry != null && matEntry.GetBestTexture(FbxTextureSlotKind.Albedo)?.EmbeddedBytes?.Length == redPng.Length,
                "Extracted embedded PNG bytes for material 'lambert1'");

            var stdMat = new StandardMaterial3D { AlbedoColor = Colors.White };
            var scene = MakeDummyScene(fbxPath, "HeroBody", "lambert1", stdMat);
            CustomModelAutoRigger.RegisterFbxManifest(scene, manifest);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene);

            Color px = SampleCenterPixel(stdMat.AlbedoTexture);
            Check(px.R > 0.80f && px.G < 0.25f && px.B < 0.25f, $"Recovered embedded red PNG onto generic 'lambert1' (pixel={px})");
            Check(!stdMat.GetMeta("IsUnresolvedMissingAlbedo").AsBool(), "Cleared IsUnresolvedMissingAlbedo after embedded recovery");
            scene.QueueFree();
        }

        private void RunTest2_Binary7500LayeredMayaPsdToNestedPng(string tempRoot)
        {
            GD.Print("[TEST 2] Binary FBX 7500 (64-bit) LayeredTexture + Maya|baseColor + .psd -> nested .png + NormalMap");
            string dir = Path.Combine(tempRoot, "t2_bin7500");
            string fbxPath = Path.Combine(dir, "maya_char.fbx");
            string nestedAlbedo = Path.Combine(dir, "textures", "character", "hero_suit_col.png");
            string nestedNormal = Path.Combine(dir, "textures", "character", "hero_suit_nrm.png");
            WriteSolidPng(nestedAlbedo, new Color(0.12f, 0.72f, 0.30f, 1f));
            WriteSolidPng(nestedNormal, new Color(0.50f, 0.50f, 1.00f, 1f));

            var objects = new BinFbxNode("Objects")
                .Child(new BinFbxNode("Material").Prop('L', 1001L).Prop('S', "M_Suit:Base\0\x01Material").Prop('S', ""))
                .Child(new BinFbxNode("LayeredTexture").Prop('L', 2001L).Prop('S', "LT_Suit\0\x01LayeredTexture").Prop('S', ""))
                .Child(new BinFbxNode("Texture").Prop('L', 3001L).Prop('S', "T_Suit\0\x01Texture").Prop('S', "")
                    .Child(new BinFbxNode("FileName").Prop('S', @"D:\Artists\MayaProject\sourceimages\hero_suit_col.psd")))
                .Child(new BinFbxNode("Texture").Prop('L', 3002L).Prop('S', "T_SuitNrm\0\x01Texture").Prop('S', "")
                    .Child(new BinFbxNode("FileName").Prop('S', @"D:\Artists\MayaProject\sourceimages\hero_suit_nrm.tga")));

            var conns = new BinFbxNode("Connections")
                .Child(new BinFbxNode("C").Prop('S', "OO").Prop('L', 3001L).Prop('L', 2001L))
                .Child(new BinFbxNode("C").Prop('S', "OP").Prop('L', 2001L).Prop('L', 1001L).Prop('S', "Maya|baseColor"))
                .Child(new BinFbxNode("C").Prop('S', "OP").Prop('L', 3002L).Prop('L', 1001L).Prop('S', "NormalMap"));

            WriteBinaryFbx(fbxPath, 7500, objects, conns);

            var manifest = FbxTextureManifestParser.TryParse(fbxPath);
            Check(manifest != null && manifest.BinaryVersion == 7500, "Parsed 64-bit binary FBX 7500 manifest");

            var stdMat = new StandardMaterial3D { AlbedoColor = Colors.White };
            // Simulate Godot sanitizing ':' -> '_' in material name
            var scene = MakeDummyScene(fbxPath, "SuitMesh", "M_Suit_Base", stdMat);
            CustomModelAutoRigger.RegisterFbxManifest(scene, manifest);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene);

            Color px = SampleCenterPixel(stdMat.AlbedoTexture);
            Check(px.G > 0.65f && px.R < 0.25f, $"Resolved LayeredTexture Maya|baseColor .psd -> nested green .png (pixel={px})");
            Check(stdMat.NormalTexture != null && stdMat.NormalEnabled, "Recovered NormalMap .tga -> nested .png via FBX manifest");
            scene.QueueFree();
        }

        private void RunTest3_AsciiFbxRenamedFbmBmpAndFuzzyMatching(string tempRoot)
        {
            GD.Print("[TEST 3] ASCII FBX + Renamed *.fbm + BMP + Prefix/Mask Fuzzy Matching");
            string dir = Path.Combine(tempRoot, "t3_ascii");
            string fbxPath = Path.Combine(dir, "renamed_char.fbx");
            // Renamed .fbm folder (does not match renamed_char.fbx stem!)
            WriteSolidBmp(Path.Combine(dir, "original_export.fbm", "face_mask_albedo.bmp"), 40, 120, 230);
            WriteSolidPng(Path.Combine(dir, "maps", "T_Armor_BaseColor.png"), new Color(0.85f, 0.65f, 0.15f, 1f));

            string ascii = @"
; FBX 7.4.0 project file
Objects:  {
    Material: 10, ""Material::M_FaceMask"", """" { }
    Material: 11, ""Material::M_Armor"", """" { }
    Texture: 20, ""Texture::Tex_Mask"", """" {
        FileName: ""C:\OldPC\face_mask_albedo.tga""
    }
}
Connections:  {
    C: ""OP"",20,10,""DiffuseColor""
}
";
            Directory.CreateDirectory(dir);
            File.WriteAllText(fbxPath, ascii, Encoding.UTF8);

            var manifest = FbxTextureManifestParser.TryParse(fbxPath);
            Check(manifest != null && !manifest.IsBinary && manifest.Materials.Count == 2, "Parsed ASCII FBX with 2 materials");

            var matMask = new StandardMaterial3D { AlbedoColor = Colors.White, ResourceName = "M_FaceMask" };
            var matArmor = new StandardMaterial3D { AlbedoColor = Colors.White, ResourceName = "M_Armor" };
            var root = new Node3D { Name = "AsciiRoot" };
            root.SetMeta("ImportedSourceFilePath", fbxPath);
            root.SetMeta("ImportedSourceBaseDir", dir);
            var m1 = new BoxMesh(); m1.SurfaceSetMaterial(0, matMask);
            var m2 = new BoxMesh(); m2.SurfaceSetMaterial(0, matArmor);
            root.AddChild(new MeshInstance3D { Name = "FaceMaskMesh", Mesh = m1 });
            root.AddChild(new MeshInstance3D { Name = "ArmorMesh", Mesh = m2 });

            CustomModelAutoRigger.RegisterFbxManifest(root, manifest);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(root);

            Color pxMask = SampleCenterPixel(matMask.AlbedoTexture);
            Color pxArmor = SampleCenterPixel(matArmor.AlbedoTexture);
            Check(pxMask.B > 0.80f && pxMask.R < 0.25f, $"Loaded BMP from renamed *.fbm for 'face_mask_albedo' (pixel={pxMask})");
            Check(pxArmor.R > 0.75f && pxArmor.G > 0.55f && pxArmor.B < 0.25f, $"Matched M_Armor -> maps/T_Armor_BaseColor.png via prefix/token fuzzy match (pixel={pxArmor})");
            root.QueueFree();
        }

        private void RunTest4_UnresolvedFlagAndRecoveryOverrides(string tempRoot)
        {
            GD.Print("[TEST 4] Unresolved Missing-Texture Flagging & Recovery (Locate Folder + Manual Assign)");
            string dir = Path.Combine(tempRoot, "t4_missing");
            string fbxPath = Path.Combine(dir, "broken_paths.fbx");
            string separateTexFolder = Path.Combine(tempRoot, "t4_user_tex_folder");
            string manualOverrideImg = Path.Combine(tempRoot, "t4_manual_override.png");
            WriteSolidPng(Path.Combine(separateTexFolder, "hair_diff.png"), new Color(0.55f, 0.20f, 0.85f, 1f));
            WriteSolidPng(manualOverrideImg, new Color(0.10f, 0.85f, 0.80f, 1f));

            string ascii = @"
Objects:  {
    Material: 100, ""Material::HairMat"", """" { }
    Texture: 200, ""Texture::HairTex"", """" {
        RelativeFilename: ""missing/hair_diff.psd""
    }
}
Connections:  {
    C: ""OP"",200,100,""DiffuseColor""
}
";
            Directory.CreateDirectory(dir);
            File.WriteAllText(fbxPath, ascii, Encoding.UTF8);

            var manifest = FbxTextureManifestParser.TryParse(fbxPath);
            var stdMat = new StandardMaterial3D { AlbedoColor = Colors.White };
            var scene = MakeDummyScene(fbxPath, "HairMesh", "HairMat", stdMat);
            CustomModelAutoRigger.RegisterFbxManifest(scene, manifest);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene);

            var statusesBefore = CustomModelAutoRigger.CollectImportedMaterialTextureStatuses(scene);
            Check(statusesBefore.Count == 1 && statusesBefore[0].IsUnresolvedMissingAlbedo && statusesBefore[0].ExpectedTextureHint == "hair_diff.psd",
                $"Flagged unresolved white FBX material with ExpectedTextureHint='{statusesBefore.FirstOrDefault()?.ExpectedTextureHint}'");

            // Recover via Locate Textures Folder (extraSearchDirs)
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene, extraSearchDirs: new[] { separateTexFolder }, forceRescanMissing: true);
            Color pxFolder = SampleCenterPixel(stdMat.AlbedoTexture);
            var statusesAfterFolder = CustomModelAutoRigger.CollectImportedMaterialTextureStatuses(scene);
            Check(pxFolder.B > 0.75f && pxFolder.R > 0.45f && !statusesAfterFolder[0].IsUnresolvedMissingAlbedo,
                $"Recovered texture via extraSearchDirs folder scan (pixel={pxFolder})");

            // Override via manual Assign Texture
            var ov = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["HairMat"] = manualOverrideImg };
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene, albedoOverrides: ov, forceRescanMissing: true);
            Color pxManual = SampleCenterPixel(stdMat.AlbedoTexture);
            Check(pxManual.G > 0.75f && pxManual.B > 0.70f && pxManual.R < 0.20f,
                $"Applied manual CustomMaterialAlbedoOverrides texture (pixel={pxManual})");
            scene.QueueFree();
        }

        private void RunTest5_WorkspaceDppStagingRoundTrip(string tempRoot)
        {
            GD.Print("[TEST 5] .dpp Workspace Staging (Nested FBX Textures + Portable Assigned Overrides)");
            string srcDir = Path.Combine(tempRoot, "t5_src");
            string srcFbx = Path.Combine(srcDir, "hero_mod.fbx");
            string extraDir = Path.Combine(tempRoot, "t5_extra_dir");
            string assignedImg = Path.Combine(tempRoot, "t5_picked_albedo.png");

            WriteSolidPng(Path.Combine(srcDir, "textures", "deep", "suit_col.png"), new Color(0.25f, 0.45f, 0.90f, 1f));
            WriteSolidPng(Path.Combine(extraDir, "boots_col.png"), new Color(0.90f, 0.45f, 0.15f, 1f));
            WriteSolidPng(assignedImg, new Color(0.95f, 0.15f, 0.55f, 1f));

            string ascii = @"
Objects:  {
    Material: 1, ""Material::SuitMat"", """" { }
    Material: 2, ""Material::BootsMat"", """" { }
    Material: 3, ""Material::VisorMat"", """" { }
    Texture: 11, ""Texture::T1"", """" { FileName: ""C:\x\suit_col.png"" }
    Texture: 12, ""Texture::T2"", """" { FileName: ""C:\x\boots_col.png"" }
}
Connections:  {
    C: ""OP"",11,1,""DiffuseColor""
    C: ""OP"",12,2,""DiffuseColor""
}
";
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(srcFbx, ascii, Encoding.UTF8);

            var opts = new CustomModelAutoRigger.RiggingOptions
            {
                CustomMaterialAlbedoOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["VisorMat"] = assignedImg
                },
                ExtraTextureSearchDirs = new List<string> { extraDir }
            };

            string stagedDir = Path.Combine(tempRoot, "t5_staged_dpp", "custom_models", "haze_model");
            var stagedOverrides = ModWorkspaceSession.StageModelFileWithDependencies(srcFbx, stagedDir, "haze_hero_mod.fbx", opts);

            // Round-trip WorkspaceCustomModelEntry JSON
            var wsEntry = WorkspaceCustomModelEntry.FromRiggingOptions("custom_models/haze_model/haze_hero_mod.fbx", "hero_mod.fbx", opts);
            wsEntry.CustomMaterialAlbedoOverrides = stagedOverrides;
            string json = JsonSerializer.Serialize(wsEntry);
            var restoredOpts = JsonSerializer.Deserialize<WorkspaceCustomModelEntry>(json)?.ToRiggingOptions();

            // Delete original source & external folders to prove staged .dpp is 100% self-contained!
            Directory.Delete(srcDir, recursive: true);
            Directory.Delete(extraDir, recursive: true);
            File.Delete(assignedImg);

            string stagedFbx = Path.Combine(stagedDir, "haze_hero_mod.fbx");
            Check(File.Exists(Path.Combine(stagedDir, "textures", "deep", "suit_col.png")), "Staged nested textures/deep/suit_col.png");
            Check(File.Exists(Path.Combine(stagedDir, "textures", "extra_0", "boots_col.png")), "Staged ExtraTextureSearchDirs into textures/extra_0/");
            Check(stagedOverrides.TryGetValue("VisorMat", out string relOv) && relOv.StartsWith("assigned_textures/", StringComparison.OrdinalIgnoreCase),
                $"Rewrote user-assigned override to portable relative path '{relOv}'");

            var manifest = FbxTextureManifestParser.TryParse(stagedFbx);
            var mSuit = new StandardMaterial3D { AlbedoColor = Colors.White, ResourceName = "SuitMat" };
            var mBoots = new StandardMaterial3D { AlbedoColor = Colors.White, ResourceName = "BootsMat" };
            var mVisor = new StandardMaterial3D { AlbedoColor = Colors.White, ResourceName = "VisorMat" };
            var reloaded = new Node3D { Name = "ReloadedDppRoot" };
            reloaded.SetMeta("ImportedSourceFilePath", stagedFbx);
            reloaded.SetMeta("ImportedSourceBaseDir", stagedDir);
            var b1 = new BoxMesh(); b1.SurfaceSetMaterial(0, mSuit);
            var b2 = new BoxMesh(); b2.SurfaceSetMaterial(0, mBoots);
            var b3 = new BoxMesh(); b3.SurfaceSetMaterial(0, mVisor);
            reloaded.AddChild(new MeshInstance3D { Name = "Suit", Mesh = b1 });
            reloaded.AddChild(new MeshInstance3D { Name = "Boots", Mesh = b2 });
            reloaded.AddChild(new MeshInstance3D { Name = "Visor", Mesh = b3 });

            CustomModelAutoRigger.RegisterFbxManifest(reloaded, manifest);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(
                reloaded,
                albedoOverrides: restoredOpts?.CustomMaterialAlbedoOverrides,
                extraSearchDirs: null, // Deleted original extraDir — must find from staged textures/extra_0/!
                forceRescanMissing: true);

            Color p1 = SampleCenterPixel(mSuit.AlbedoTexture);
            Color p2 = SampleCenterPixel(mBoots.AlbedoTexture);
            Color p3 = SampleCenterPixel(mVisor.AlbedoTexture);
            Check(p1.B > 0.80f, $"Reloaded nested suit texture cleanly after source deletion (pixel={p1})");
            Check(p2.R > 0.80f && p2.G > 0.35f, $"Reloaded extra-folder boots texture cleanly after source deletion (pixel={p2})");
            Check(p3.R > 0.85f && p3.B > 0.45f, $"Reloaded portable relative assigned_textures/ visor override cleanly (pixel={p3})");
            reloaded.QueueFree();
        }

        private static void WriteSolidDdsRgba8(string path, byte r, byte g, byte b, byte a = 255)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Minimal valid 2x2 uncompressed RGBA8 DDS (128-byte header + 16 bytes pixel data)
            byte[] dds = new byte[128 + 16];
            dds[0] = (byte)'D'; dds[1] = (byte)'D'; dds[2] = (byte)'S'; dds[3] = (byte)' ';
            BitConverter.GetBytes(124u).CopyTo(dds, 4);      // dwSize
            BitConverter.GetBytes(0x1007u).CopyTo(dds, 8);   // CAPS | HEIGHT | WIDTH | PIXELFORMAT
            BitConverter.GetBytes(2u).CopyTo(dds, 12);       // dwHeight
            BitConverter.GetBytes(2u).CopyTo(dds, 16);       // dwWidth
            BitConverter.GetBytes(8u).CopyTo(dds, 20);       // dwPitchOrLinearSize
            BitConverter.GetBytes(32u).CopyTo(dds, 76);      // ddspf.dwSize
            BitConverter.GetBytes(0x41u).CopyTo(dds, 80);    // DDPF_RGB | DDPF_ALPHAPIXELS
            BitConverter.GetBytes(32u).CopyTo(dds, 88);      // dwRGBBitCount
            BitConverter.GetBytes(0x000000FFu).CopyTo(dds, 92);  // RMask
            BitConverter.GetBytes(0x0000FF00u).CopyTo(dds, 96);  // GMask
            BitConverter.GetBytes(0x00FF0000u).CopyTo(dds, 100); // BMask
            BitConverter.GetBytes(0xFF000000u).CopyTo(dds, 104); // AMask
            BitConverter.GetBytes(0x1000u).CopyTo(dds, 108); // DDSCAPS_TEXTURE
            for (int i = 0; i < 4; i++)
            {
                int off = 128 + i * 4;
                dds[off + 0] = r;
                dds[off + 1] = g;
                dds[off + 2] = b;
                dds[off + 3] = a;
            }
            File.WriteAllBytes(path, dds);
        }

        private void RunTest6_DdsDecodingAndSingleTextureFallback(string tempRoot)
        {
            GD.Print("[TEST 6] DDS Texture Decoding + Single-Texture Unrelated-Name Fallback + Parent ../textures/");
            string rootDir = Path.Combine(tempRoot, "t6_dds");
            string modelDir = Path.Combine(rootDir, "models");
            string fbxPath = Path.Combine(modelDir, "prop_crate.fbx");
            string ddsPath = Path.Combine(rootDir, "textures", "tex_001.dds"); // Parent ../textures/ + unrelated name!
            WriteSolidDdsRgba8(ddsPath, 30, 210, 190);
            Directory.CreateDirectory(modelDir);
            File.WriteAllText(fbxPath, "; empty ascii fbx stub\n", Encoding.UTF8);

            var stdMat = new StandardMaterial3D { AlbedoColor = Colors.White };
            var scene = MakeDummyScene(fbxPath, "Mesh_01", "DefaultMaterial", stdMat);
            CustomModelAutoRigger.SanitizeImportedModelMaterials(scene);

            Color px = SampleCenterPixel(stdMat.AlbedoTexture);
            Check(px.G > 0.75f && px.B > 0.65f && px.R < 0.25f,
                $"Loaded parent ../textures/tex_001.dds via single-texture fallback (pixel={px})");
            Check(!stdMat.GetMeta("IsUnresolvedMissingAlbedo").AsBool(),
                "Cleared IsUnresolvedMissingAlbedo for DDS single-texture fallback");
            scene.QueueFree();
        }
    }
}
