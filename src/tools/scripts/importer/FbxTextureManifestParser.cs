using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Godot;

namespace DeadlockPlayground.Importer
{
    public enum FbxTextureSlotKind
    {
        Unknown = 0,
        Albedo = 1,
        Normal = 2,
        Roughness = 3,
        Metallic = 4,
        AmbientOcclusion = 5,
        Emissive = 6,
        Opacity = 7
    }

    public sealed class FbxEmbeddedMediaInfo
    {
        public long VideoId { get; set; }
        public string Name { get; set; } = "";
        public string FileName { get; set; } = "";
        public string RelativeFilename { get; set; } = "";
        public byte[] ContentBytes { get; set; }
    }

    public sealed class FbxTextureRefInfo
    {
        public long TextureId { get; set; }
        public string Name { get; set; } = "";
        public string FileName { get; set; } = "";
        public string RelativeFilename { get; set; } = "";
        public string MediaName { get; set; } = "";
        public FbxTextureSlotKind SlotKind { get; set; } = FbxTextureSlotKind.Unknown;
        public string PropertyName { get; set; } = "";
        public FbxEmbeddedMediaInfo LinkedVideo { get; set; }

        public string BestPathHint =>
            !string.IsNullOrWhiteSpace(RelativeFilename) ? RelativeFilename :
            !string.IsNullOrWhiteSpace(FileName) ? FileName :
            !string.IsNullOrWhiteSpace(LinkedVideo?.RelativeFilename) ? LinkedVideo.RelativeFilename :
            !string.IsNullOrWhiteSpace(LinkedVideo?.FileName) ? LinkedVideo.FileName :
            Name;

        public byte[] EmbeddedBytes => LinkedVideo?.ContentBytes;
    }

    public sealed class FbxMaterialManifestEntry
    {
        public long MaterialId { get; set; }
        public string RawName { get; set; } = "";
        public List<FbxTextureRefInfo> Textures { get; } = new();
        public Color? DiffuseColor { get; set; }
        public Color? EmissiveColor { get; set; }
        public float? DiffuseFactor { get; set; }
        public float? EmissiveFactor { get; set; }

        public FbxTextureRefInfo GetBestTexture(FbxTextureSlotKind kind)
        {
            var exact = Textures.FirstOrDefault(t => t.SlotKind == kind);
            if (exact != null) return exact;
            if (kind == FbxTextureSlotKind.Albedo)
            {
                // Fallback to untyped OO connection if no explicit DiffuseColor/BaseColor OP link exists
                var untyped = Textures.FirstOrDefault(t => t.SlotKind == FbxTextureSlotKind.Unknown);
                if (untyped != null) return untyped;
            }
            return null;
        }
    }

    public sealed class FbxTextureManifest
    {
        public string SourceFilePath { get; set; } = "";
        public bool IsBinary { get; set; }
        public uint BinaryVersion { get; set; }
        public List<FbxMaterialManifestEntry> Materials { get; } = new();
        public List<FbxEmbeddedMediaInfo> AllVideos { get; } = new();
        public List<FbxTextureRefInfo> AllTextures { get; } = new();

        public FbxMaterialManifestEntry FindMaterial(string rawMaterialName, string disambiguatedName = null)
        {
            if (Materials.Count == 0) return null;

            static string SanitizeGodotLike(string s)
            {
                if (string.IsNullOrWhiteSpace(s)) return "";
                var sb = new StringBuilder(s.Length);
                foreach (char c in s.Trim())
                {
                    if (char.IsLetterOrDigit(c) || c == '_') sb.Append(char.ToLowerInvariant(c));
                    else sb.Append('_');
                }
                return sb.ToString();
            }

            static string Compact(string s)
            {
                if (string.IsNullOrWhiteSpace(s)) return "";
                var sb = new StringBuilder(s.Length);
                foreach (char c in s)
                {
                    if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
                }
                return sb.ToString();
            }

            string[] candidates = new[] { rawMaterialName, disambiguatedName }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (string cand in candidates)
            {
                var exact = Materials.FirstOrDefault(m => string.Equals(m.RawName, cand, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            foreach (string cand in candidates)
            {
                string san = SanitizeGodotLike(cand);
                if (string.IsNullOrEmpty(san)) continue;
                var match = Materials.FirstOrDefault(m => SanitizeGodotLike(m.RawName) == san);
                if (match != null) return match;
            }

            foreach (string cand in candidates)
            {
                string comp = Compact(cand);
                if (comp.Length < 3) continue;
                var match = Materials.FirstOrDefault(m => Compact(m.RawName) == comp);
                if (match != null) return match;
            }

            // If FBX has only one material and Godot renamed it generically, return it cleanly.
            if (Materials.Count == 1)
                return Materials[0];

            return null;
        }
    }

    /// <summary>
    /// Lightweight, dependency-free Binary (v7100-v7700+, 32-bit and 64-bit offsets) and ASCII FBX
    /// Material/Texture/Video/Connections manifest parser. Extracts exact material-to-texture bindings
    /// and raw embedded Video.Content blobs so FBX imports recover textures even when Godot's FbxDocument
    /// drops Maya/3dsMax/Unity/Unreal shader slots, LayeredTextures, absolute paths, or embedded media.
    /// </summary>
    public static class FbxTextureManifestParser
    {
        private static readonly byte[] BinaryMagic = Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0");

        private sealed class ConnectionEdge
        {
            public string Type; // "OO" or "OP"
            public long ChildId;
            public long ParentId;
            public string Property;
        }

        public static FbxTextureManifest TryParse(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return null;

            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 27) return null;

                byte[] header = new byte[27];
                int read = fs.Read(header, 0, 27);
                if (read < 27) return null;

                bool isBinary = true;
                for (int i = 0; i < BinaryMagic.Length; i++)
                {
                    if (header[i] != BinaryMagic[i])
                    {
                        isBinary = false;
                        break;
                    }
                }

                fs.Position = 0;
                if (isBinary)
                {
                    uint version = BitConverter.ToUInt32(header, 23);
                    return ParseBinary(fs, filePath, version);
                }

                return ParseAscii(fs, filePath);
            }
            catch (Exception ex)
            {
                GD.Print($"[FbxTextureManifestParser] Non-fatal parse warning for '{Path.GetFileName(filePath)}': {ex.Message}");
                return null;
            }
        }

        #region Binary FBX Parser

        private static FbxTextureManifest ParseBinary(Stream stream, string filePath, uint version)
        {
            var manifest = new FbxTextureManifest
            {
                SourceFilePath = filePath,
                IsBinary = true,
                BinaryVersion = version
            };

            bool is64Bit = version >= 7500;
            stream.Position = 27;

            var materialsById = new Dictionary<long, FbxMaterialManifestEntry>();
            var texturesById = new Dictionary<long, FbxTextureRefInfo>();
            var videosById = new Dictionary<long, FbxEmbeddedMediaInfo>();
            var layeredTextureIds = new HashSet<long>();
            var connections = new List<ConnectionEdge>();

            using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            long fileLen = stream.Length;

            while (stream.Position < fileLen)
            {
                if (!TryReadNodeHeader(br, is64Bit, fileLen, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break; // End sentinel

                if (endOffset <= stream.Position || endOffset > fileLen)
                    break;

                if (nodeName == "Objects")
                {
                    SkipProperties(br, propListLen, endOffset);
                    ParseBinaryObjects(br, is64Bit, endOffset, materialsById, texturesById, videosById, layeredTextureIds);
                }
                else if (nodeName == "Connections")
                {
                    SkipProperties(br, propListLen, endOffset);
                    ParseBinaryConnections(br, is64Bit, endOffset, connections);
                }

                // Always seek cleanly to endOffset (O(1) skip for Geometry, AnimationCurve, etc.)
                stream.Position = endOffset;
            }

            FinalizeManifest(manifest, materialsById, texturesById, videosById, layeredTextureIds, connections);
            return manifest;
        }

        private static bool TryReadNodeHeader(
            BinaryReader br,
            bool is64Bit,
            long limitOffset,
            out long endOffset,
            out long numProps,
            out long propListLen,
            out string name)
        {
            endOffset = 0;
            numProps = 0;
            propListLen = 0;
            name = "";

            int headerMinBytes = is64Bit ? 25 : 13;
            if (br.BaseStream.Position + headerMinBytes > limitOffset)
                return false;

            if (is64Bit)
            {
                endOffset = (long)br.ReadUInt64();
                numProps = (long)br.ReadUInt64();
                propListLen = (long)br.ReadUInt64();
            }
            else
            {
                endOffset = br.ReadUInt32();
                numProps = br.ReadUInt32();
                propListLen = br.ReadUInt32();
            }

            byte nameLen = br.ReadByte();
            if (nameLen > 0)
            {
                if (br.BaseStream.Position + nameLen > limitOffset)
                    return false;
                name = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
            }
            return true;
        }

        private static void SkipProperties(BinaryReader br, long propListLen, long endOffset)
        {
            long target = Math.Min(endOffset, br.BaseStream.Position + Math.Max(0, propListLen));
            br.BaseStream.Position = target;
        }

        private static List<object> ReadNodeProperties(BinaryReader br, long numProps, long propListLen, long endOffset, bool captureRawBytes)
        {
            var props = new List<object>((int)Math.Min(numProps, 16));
            long propEnd = Math.Min(endOffset, br.BaseStream.Position + Math.Max(0, propListLen));

            for (long i = 0; i < numProps && br.BaseStream.Position < propEnd; i++)
            {
                char typeCode = (char)br.ReadByte();
                switch (typeCode)
                {
                    case 'Y': props.Add(br.ReadInt16()); break;
                    case 'C': props.Add(br.ReadByte() != 0); break;
                    case 'I': props.Add(br.ReadInt32()); break;
                    case 'F': props.Add(br.ReadSingle()); break;
                    case 'D': props.Add(br.ReadDouble()); break;
                    case 'L': props.Add(br.ReadInt64()); break;
                    case 'S':
                    {
                        uint len = br.ReadUInt32();
                        if (br.BaseStream.Position + len > propEnd) { br.BaseStream.Position = propEnd; break; }
                        byte[] bytes = br.ReadBytes((int)len);
                        props.Add(Encoding.UTF8.GetString(bytes));
                        break;
                    }
                    case 'R':
                    {
                        uint len = br.ReadUInt32();
                        if (br.BaseStream.Position + len > propEnd) { br.BaseStream.Position = propEnd; break; }
                        if (captureRawBytes && len > 0 && len <= 64 * 1024 * 1024)
                        {
                            props.Add(br.ReadBytes((int)len));
                        }
                        else
                        {
                            br.BaseStream.Position += len;
                            props.Add(null);
                        }
                        break;
                    }
                    case 'f':
                    case 'd':
                    case 'l':
                    case 'i':
                    case 'b':
                    {
                        if (br.BaseStream.Position + 12 > propEnd) { br.BaseStream.Position = propEnd; break; }
                        uint arrayLen = br.ReadUInt32();
                        uint encoding = br.ReadUInt32();
                        uint compLen = br.ReadUInt32();
                        long dataBytes = encoding == 1
                            ? compLen
                            : (long)arrayLen * (typeCode == 'd' || typeCode == 'l' ? 8 : (typeCode == 'b' ? 1 : 4));
                        if (captureRawBytes && typeCode == 'b' && dataBytes > 0 && dataBytes <= 64 * 1024 * 1024 && br.BaseStream.Position + dataBytes <= propEnd)
                        {
                            byte[] raw = br.ReadBytes((int)dataBytes);
                            if (encoding == 1)
                            {
                                props.Add(TryDecompressZlib(raw));
                            }
                            else
                            {
                                props.Add(raw);
                            }
                        }
                        else
                        {
                            br.BaseStream.Position = Math.Min(propEnd, br.BaseStream.Position + Math.Max(0, dataBytes));
                            props.Add(null);
                        }
                        break;
                    }
                    default:
                        br.BaseStream.Position = propEnd;
                        break;
                }
            }

            br.BaseStream.Position = propEnd;
            return props;
        }

        private static byte[] TryDecompressZlib(byte[] compressed)
        {
            if (compressed == null || compressed.Length < 2) return null;
            try
            {
                using var input = new MemoryStream(compressed);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                return output.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static void ParseBinaryObjects(
            BinaryReader br,
            bool is64Bit,
            long parentEnd,
            Dictionary<long, FbxMaterialManifestEntry> materialsById,
            Dictionary<long, FbxTextureRefInfo> texturesById,
            Dictionary<long, FbxEmbeddedMediaInfo> videosById,
            HashSet<long> layeredTextureIds)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "Material")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    long id = TryExtractObjectId(props, out string objName);
                    if (id != 0)
                    {
                        var entry = new FbxMaterialManifestEntry { MaterialId = id, RawName = CleanFbxObjectName(objName, "Material") };
                        ParseBinaryMaterialChildren(br, is64Bit, endOffset, entry);
                        materialsById[id] = entry;
                    }
                }
                else if (nodeName == "Texture")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    long id = TryExtractObjectId(props, out string objName);
                    if (id != 0)
                    {
                        var tex = new FbxTextureRefInfo { TextureId = id, Name = CleanFbxObjectName(objName, "Texture") };
                        ParseBinaryTextureChildren(br, is64Bit, endOffset, tex);
                        texturesById[id] = tex;
                    }
                }
                else if (nodeName == "LayeredTexture")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    long id = TryExtractObjectId(props, out _);
                    if (id != 0) layeredTextureIds.Add(id);
                }
                else if (nodeName == "Video")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    long id = TryExtractObjectId(props, out string objName);
                    if (id != 0)
                    {
                        var vid = new FbxEmbeddedMediaInfo { VideoId = id, Name = CleanFbxObjectName(objName, "Video") };
                        ParseBinaryVideoChildren(br, is64Bit, endOffset, vid);
                        videosById[id] = vid;
                    }
                }

                br.BaseStream.Position = endOffset;
            }
        }

        private static void ParseBinaryMaterialChildren(BinaryReader br, bool is64Bit, long parentEnd, FbxMaterialManifestEntry entry)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "Properties70" || nodeName == "Properties60")
                {
                    SkipProperties(br, propListLen, endOffset);
                    ParseBinaryMaterialProperties70(br, is64Bit, endOffset, entry);
                }

                br.BaseStream.Position = endOffset;
            }
        }

        private static void ParseBinaryMaterialProperties70(BinaryReader br, bool is64Bit, long parentEnd, FbxMaterialManifestEntry entry)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "P" && numProps >= 5)
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    string pName = props.Count > 0 ? props[0] as string : null;
                    if (!string.IsNullOrEmpty(pName))
                    {
                        if (pName.Equals("DiffuseColor", StringComparison.OrdinalIgnoreCase) && props.Count >= 7)
                        {
                            entry.DiffuseColor = new Color(ToFloat(props[4]), ToFloat(props[5]), ToFloat(props[6]), 1f);
                        }
                        else if (pName.Equals("EmissiveColor", StringComparison.OrdinalIgnoreCase) && props.Count >= 7)
                        {
                            entry.EmissiveColor = new Color(ToFloat(props[4]), ToFloat(props[5]), ToFloat(props[6]), 1f);
                        }
                        else if (pName.Equals("DiffuseFactor", StringComparison.OrdinalIgnoreCase) && props.Count >= 5)
                        {
                            entry.DiffuseFactor = ToFloat(props[4]);
                        }
                        else if (pName.Equals("EmissiveFactor", StringComparison.OrdinalIgnoreCase) && props.Count >= 5)
                        {
                            entry.EmissiveFactor = ToFloat(props[4]);
                        }
                    }
                }

                br.BaseStream.Position = endOffset;
            }
        }

        private static void ParseBinaryTextureChildren(BinaryReader br, bool is64Bit, long parentEnd, FbxTextureRefInfo tex)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "FileName" || nodeName == "RelativeFilename" || nodeName == "Media")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    string s = props.FirstOrDefault(p => p is string) as string ?? "";
                    if (nodeName == "FileName") tex.FileName = s;
                    else if (nodeName == "RelativeFilename") tex.RelativeFilename = s;
                    else if (nodeName == "Media") tex.MediaName = CleanFbxObjectName(s, "Video");
                }

                br.BaseStream.Position = endOffset;
            }
        }

        private static void ParseBinaryVideoChildren(BinaryReader br, bool is64Bit, long parentEnd, FbxEmbeddedMediaInfo vid)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "FileName" || nodeName == "RelativeFilename")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    string s = props.FirstOrDefault(p => p is string) as string ?? "";
                    if (nodeName == "FileName") vid.FileName = s;
                    else vid.RelativeFilename = s;
                }
                else if (nodeName == "Content")
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: true);
                    byte[] raw = props.FirstOrDefault(p => p is byte[]) as byte[];
                    if (raw != null && raw.Length >= 16)
                    {
                        vid.ContentBytes = raw;
                    }
                }

                br.BaseStream.Position = endOffset;
            }
        }

        private static void ParseBinaryConnections(BinaryReader br, bool is64Bit, long parentEnd, List<ConnectionEdge> connections)
        {
            int sentinelSize = is64Bit ? 25 : 13;
            while (br.BaseStream.Position + sentinelSize <= parentEnd)
            {
                if (!TryReadNodeHeader(br, is64Bit, parentEnd, out long endOffset, out long numProps, out long propListLen, out string nodeName))
                    break;
                if (endOffset == 0 && numProps == 0 && propListLen == 0 && string.IsNullOrEmpty(nodeName))
                    break;
                if (endOffset <= br.BaseStream.Position || endOffset > parentEnd)
                    break;

                if (nodeName == "C" && numProps >= 3)
                {
                    var props = ReadNodeProperties(br, numProps, propListLen, endOffset, captureRawBytes: false);
                    if (props.Count >= 3 && props[0] is string cType)
                    {
                        long childId = ToLong(props[1]);
                        long parentId = ToLong(props[2]);
                        string propName = props.Count >= 4 ? (props[3] as string ?? "") : "";
                        if (childId != 0 && parentId != 0)
                        {
                            connections.Add(new ConnectionEdge
                            {
                                Type = cType,
                                ChildId = childId,
                                ParentId = parentId,
                                Property = propName
                            });
                        }
                    }
                }

                br.BaseStream.Position = endOffset;
            }
        }

        #endregion

        #region ASCII FBX Parser

        private static FbxTextureManifest ParseAscii(Stream stream, string filePath)
        {
            var manifest = new FbxTextureManifest
            {
                SourceFilePath = filePath,
                IsBinary = false,
                BinaryVersion = 0
            };

            // Guard against huge ASCII geometry dumps exhausting RAM — scan line by line instead of ReadAllText.
            var materialsById = new Dictionary<long, FbxMaterialManifestEntry>();
            var texturesById = new Dictionary<long, FbxTextureRefInfo>();
            var videosById = new Dictionary<long, FbxEmbeddedMediaInfo>();
            var layeredTextureIds = new HashSet<long>();
            var connections = new List<ConnectionEdge>();

            var reMaterial = new Regex(@"^\s*Material:\s*(\d+)\s*,\s*""([^""]*)""", RegexOptions.Compiled);
            var reTexture = new Regex(@"^\s*Texture:\s*(\d+)\s*,\s*""([^""]*)""", RegexOptions.Compiled);
            var reLayered = new Regex(@"^\s*LayeredTexture:\s*(\d+)\s*,", RegexOptions.Compiled);
            var reVideo = new Regex(@"^\s*Video:\s*(\d+)\s*,\s*""([^""]*)""", RegexOptions.Compiled);
            var reFileName = new Regex(@"\bFileName:\s*""([^""]*)""", RegexOptions.Compiled);
            var reRelFileName = new Regex(@"\bRelativeFilename:\s*""([^""]*)""", RegexOptions.Compiled);
            var reMedia = new Regex(@"\bMedia:\s*""([^""]*)""", RegexOptions.Compiled);
            var reConn = new Regex(@"^\s*C:\s*""(OO|OP)""\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*""([^""]*)"")?", RegexOptions.Compiled);

            void ApplyInlineProps(string text, FbxTextureRefInfo t, FbxEmbeddedMediaInfo v)
            {
                var fm = reFileName.Match(text);
                if (fm.Success)
                {
                    if (t != null) t.FileName = fm.Groups[1].Value;
                    if (v != null) v.FileName = fm.Groups[1].Value;
                }
                var rm = reRelFileName.Match(text);
                if (rm.Success)
                {
                    if (t != null) t.RelativeFilename = rm.Groups[1].Value;
                    if (v != null) v.RelativeFilename = rm.Groups[1].Value;
                }
                if (t != null)
                {
                    var mm = reMedia.Match(text);
                    if (mm.Success) t.MediaName = CleanFbxObjectName(mm.Groups[1].Value, "Video");
                }
            }

            FbxTextureRefInfo activeTex = null;
            FbxEmbeddedMediaInfo activeVid = null;
            int activeBlockDepth = 0;

            using var sr = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536, leaveOpen: true);
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                if (activeTex != null || activeVid != null)
                {
                    ApplyInlineProps(line, activeTex, activeVid);

                    activeBlockDepth += CountChar(line, '{') - CountChar(line, '}');
                    if (activeBlockDepth <= 0)
                    {
                        activeTex = null;
                        activeVid = null;
                        activeBlockDepth = 0;
                    }
                    continue;
                }

                if (line.Contains("Material:", StringComparison.Ordinal))
                {
                    var m = reMaterial.Match(line);
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long id))
                    {
                        materialsById[id] = new FbxMaterialManifestEntry
                        {
                            MaterialId = id,
                            RawName = CleanFbxObjectName(m.Groups[2].Value, "Material")
                        };
                    }
                }
                else if (line.Contains("LayeredTexture:", StringComparison.Ordinal))
                {
                    var m = reLayered.Match(line);
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long id))
                        layeredTextureIds.Add(id);
                }
                else if (line.Contains("Texture:", StringComparison.Ordinal))
                {
                    var m = reTexture.Match(line);
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long id))
                    {
                        var tex = new FbxTextureRefInfo
                        {
                            TextureId = id,
                            Name = CleanFbxObjectName(m.Groups[2].Value, "Texture")
                        };
                        texturesById[id] = tex;
                        ApplyInlineProps(line, tex, null);
                        int delta = CountChar(line, '{') - CountChar(line, '}');
                        if (delta > 0) { activeTex = tex; activeBlockDepth = delta; }
                    }
                }
                else if (line.Contains("Video:", StringComparison.Ordinal))
                {
                    var m = reVideo.Match(line);
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long id))
                    {
                        var vid = new FbxEmbeddedMediaInfo
                        {
                            VideoId = id,
                            Name = CleanFbxObjectName(m.Groups[2].Value, "Video")
                        };
                        videosById[id] = vid;
                        ApplyInlineProps(line, null, vid);
                        int delta = CountChar(line, '{') - CountChar(line, '}');
                        if (delta > 0) { activeVid = vid; activeBlockDepth = delta; }
                    }
                }
                else if (line.Contains("C:", StringComparison.Ordinal))
                {
                    var m = reConn.Match(line);
                    if (m.Success &&
                        long.TryParse(m.Groups[2].Value, out long childId) &&
                        long.TryParse(m.Groups[3].Value, out long parentId))
                    {
                        connections.Add(new ConnectionEdge
                        {
                            Type = m.Groups[1].Value,
                            ChildId = childId,
                            ParentId = parentId,
                            Property = m.Groups[4].Success ? m.Groups[4].Value : ""
                        });
                    }
                }
            }

            FinalizeManifest(manifest, materialsById, texturesById, videosById, layeredTextureIds, connections);
            return manifest;
        }

        private static int CountChar(string s, char ch)
        {
            int c = 0;
            for (int i = 0; i < s.Length; i++) if (s[i] == ch) c++;
            return c;
        }

        #endregion

        #region Graph Resolution & Slot Classification

        private static void FinalizeManifest(
            FbxTextureManifest manifest,
            Dictionary<long, FbxMaterialManifestEntry> materialsById,
            Dictionary<long, FbxTextureRefInfo> texturesById,
            Dictionary<long, FbxEmbeddedMediaInfo> videosById,
            HashSet<long> layeredTextureIds,
            List<ConnectionEdge> connections)
        {
            // 1. Link Videos -> Textures (explicit OO connections first, then Media name fallback)
            foreach (var edge in connections)
            {
                if (videosById.TryGetValue(edge.ChildId, out var vid) &&
                    texturesById.TryGetValue(edge.ParentId, out var tex))
                {
                    tex.LinkedVideo ??= vid;
                }
            }
            var videosByName = new Dictionary<string, FbxEmbeddedMediaInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var vid in videosById.Values)
            {
                if (!string.IsNullOrWhiteSpace(vid.Name) && !videosByName.ContainsKey(vid.Name))
                    videosByName[vid.Name] = vid;
            }
            foreach (var tex in texturesById.Values)
            {
                if (tex.LinkedVideo == null && !string.IsNullOrWhiteSpace(tex.MediaName) &&
                    videosByName.TryGetValue(tex.MediaName, out var vid))
                {
                    tex.LinkedVideo = vid;
                }
            }

            // 2. Collect LayeredTexture -> child Textures
            var layeredToTextures = new Dictionary<long, List<FbxTextureRefInfo>>();
            foreach (var edge in connections)
            {
                if (layeredTextureIds.Contains(edge.ParentId) && texturesById.TryGetValue(edge.ChildId, out var childTex))
                {
                    if (!layeredToTextures.TryGetValue(edge.ParentId, out var list))
                    {
                        list = new List<FbxTextureRefInfo>();
                        layeredToTextures[edge.ParentId] = list;
                    }
                    list.Add(childTex);
                }
            }

            // 3. Link Textures (direct or via LayeredTexture) -> Materials with slot classification
            void AttachTexToMat(FbxMaterialManifestEntry mat, FbxTextureRefInfo srcTex, string propName)
            {
                var slot = ClassifySlot(propName, srcTex.BestPathHint);
                var bound = new FbxTextureRefInfo
                {
                    TextureId = srcTex.TextureId,
                    Name = srcTex.Name,
                    FileName = srcTex.FileName,
                    RelativeFilename = srcTex.RelativeFilename,
                    MediaName = srcTex.MediaName,
                    LinkedVideo = srcTex.LinkedVideo,
                    PropertyName = propName ?? "",
                    SlotKind = slot
                };
                mat.Textures.Add(bound);
            }

            foreach (var edge in connections)
            {
                if (!materialsById.TryGetValue(edge.ParentId, out var mat))
                    continue;

                if (texturesById.TryGetValue(edge.ChildId, out var tex))
                {
                    AttachTexToMat(mat, tex, edge.Property);
                }
                else if (layeredToTextures.TryGetValue(edge.ChildId, out var layeredList))
                {
                    foreach (var lt in layeredList)
                    {
                        AttachTexToMat(mat, lt, edge.Property);
                    }
                }
            }

            manifest.Materials.AddRange(materialsById.Values);
            manifest.AllTextures.AddRange(texturesById.Values);
            manifest.AllVideos.AddRange(videosById.Values);
        }

        public static FbxTextureSlotKind ClassifySlot(string fbxPropertyName, string fileHint = null)
        {
            string p = (fbxPropertyName ?? "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(p))
            {
                if (p.Contains("diffuse") || p.Contains("basecolor") || p.Contains("base_color") ||
                    p.Contains("albedo") || p.Contains("tex_color") || p.Contains("maintex") ||
                    p.Contains("basemap") || p.EndsWith("|color", StringComparison.Ordinal) || p == "color")
                    return FbxTextureSlotKind.Albedo;

                if (p.Contains("normal") || p.Contains("bump"))
                    return FbxTextureSlotKind.Normal;

                if (p.Contains("rough") || p.Contains("gloss") || p.Contains("shininess"))
                    return FbxTextureSlotKind.Roughness;

                if (p.Contains("metal"))
                    return FbxTextureSlotKind.Metallic;

                if (p.Contains("occlusion") || p.Contains("ambient") || p.Contains("_ao") || p.Contains("tex_ao"))
                    return FbxTextureSlotKind.AmbientOcclusion;

                if (p.Contains("emiss") || p.Contains("selfillum"))
                    return FbxTextureSlotKind.Emissive;

                if (p.Contains("transpar") || p.Contains("opac") || p.Contains("alpha"))
                    return FbxTextureSlotKind.Opacity;
            }

            // If connected via untyped OO link, infer from filename tokens only when unambiguous
            string f = Path.GetFileNameWithoutExtension(fileHint ?? "").ToLowerInvariant();
            if (!string.IsNullOrEmpty(f))
            {
                if (HasStandaloneToken(f, "normal") || HasStandaloneToken(f, "nrm") || HasStandaloneToken(f, "norm") || HasStandaloneToken(f, "bump"))
                    return FbxTextureSlotKind.Normal;
                if (HasStandaloneToken(f, "rough") || HasStandaloneToken(f, "roughness") || HasStandaloneToken(f, "gloss"))
                    return FbxTextureSlotKind.Roughness;
                if (HasStandaloneToken(f, "metallic") || HasStandaloneToken(f, "metalness"))
                    return FbxTextureSlotKind.Metallic;
                if (HasStandaloneToken(f, "ao") || HasStandaloneToken(f, "occlusion"))
                    return FbxTextureSlotKind.AmbientOcclusion;
                if (HasStandaloneToken(f, "emissive") || HasStandaloneToken(f, "emission"))
                    return FbxTextureSlotKind.Emissive;
                if (HasStandaloneToken(f, "opacity") || HasStandaloneToken(f, "alpha"))
                    return FbxTextureSlotKind.Opacity;
                if (HasStandaloneToken(f, "albedo") || HasStandaloneToken(f, "diffuse") || HasStandaloneToken(f, "basecolor") ||
                    HasStandaloneToken(f, "color") || HasStandaloneToken(f, "diff") || HasStandaloneToken(f, "bc") || HasStandaloneToken(f, "d"))
                    return FbxTextureSlotKind.Albedo;
            }

            return FbxTextureSlotKind.Unknown;
        }

        private static bool HasStandaloneToken(string lowerStem, string token)
        {
            if (string.IsNullOrEmpty(lowerStem) || string.IsNullOrEmpty(token)) return false;
            string[] parts = lowerStem.Split(new[] { '_', '-', '.', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Equals(token, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static long TryExtractObjectId(List<object> props, out string name)
        {
            name = "";
            if (props == null || props.Count == 0) return 0;
            long id = ToLong(props[0]);
            if (props.Count >= 2 && props[1] is string s) name = s;
            return id;
        }

        private static string CleanFbxObjectName(string raw, string classTag)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            // Binary FBX separates object name and class with "\0\x01"
            int nullIdx = raw.IndexOf('\0');
            string cleaned = nullIdx >= 0 ? raw[..nullIdx] : raw;
            // ASCII FBX prefixes object names with "Material::", "Texture::", "Video::"
            string prefix = classTag + "::";
            if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[prefix.Length..];
            else
            {
                int dblColon = cleaned.IndexOf("::", StringComparison.Ordinal);
                if (dblColon >= 0) cleaned = cleaned[(dblColon + 2)..];
            }
            return cleaned.Trim();
        }

        private static long ToLong(object o) => o switch
        {
            long l => l,
            int i => i,
            short s => s,
            double d => (long)d,
            float f => (long)f,
            _ => 0L
        };

        private static float ToFloat(object o) => o switch
        {
            double d => (float)d,
            float f => f,
            int i => i,
            long l => l,
            _ => 0f
        };

        #endregion
    }
}
