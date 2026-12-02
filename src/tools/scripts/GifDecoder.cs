#nullable enable
using System;
using System.Collections.Generic;

namespace DeadlockPlayground.Tools;

/// <summary>
/// Pure-C#, zero-dependency GIF87a / GIF89a animated image decoder.
/// Runs safely on background worker threads and outputs composited RGBA8 frames
/// with per-frame display delays suitable for Godot <see cref="Godot.Image.CreateFromData"/>.
/// </summary>
public static class GifDecoder
{
    public sealed class DecodedGifFrame
    {
        public byte[] RgbaPixels { get; init; } = Array.Empty<byte>();
        public float DelaySeconds { get; init; } = 0.1f;
    }

    public sealed class DecodedGif
    {
        public int Width { get; init; }
        public int Height { get; init; }
        public List<DecodedGifFrame> Frames { get; init; } = new();
    }

    public static bool IsGifHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6) return false;
        return data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F' &&
               data[3] == (byte)'8' && (data[4] == (byte)'7' || data[4] == (byte)'9') &&
               data[5] == (byte)'a';
    }

    /// <summary>
    /// Decodes a GIF byte buffer into composited RGBA8 frames.
    /// Caps frame count and dimensions defensively to protect UI memory.
    /// </summary>
    public static DecodedGif? Decode(byte[] data, int maxFrames = 300, int maxDimension = 2048)
    {
        if (data == null || !IsGifHeader(data) || data.Length < 14)
            return null;

        int pos = 6;
        int canvasWidth = ReadUInt16LE(data, ref pos);
        int canvasHeight = ReadUInt16LE(data, ref pos);
        if (canvasWidth <= 0 || canvasHeight <= 0 || canvasWidth > maxDimension || canvasHeight > maxDimension)
            return null;

        byte packed = data[pos++];
        bool hasGct = (packed & 0x80) != 0;
        int gctSize = 1 << ((packed & 0x07) + 1);
        byte bgColorIndex = data[pos++];
        pos++; // pixel aspect ratio

        byte[]? globalColorTable = null;
        if (hasGct)
        {
            int byteCount = gctSize * 3;
            if (pos + byteCount > data.Length) return null;
            globalColorTable = new byte[byteCount];
            Buffer.BlockCopy(data, pos, globalColorTable, 0, byteCount);
            pos += byteCount;
        }

        int pixelCount = canvasWidth * canvasHeight;
        byte[] canvas = new byte[pixelCount * 4];
        byte[]? previousCanvas = null;

        var frames = new List<DecodedGifFrame>();

        // Graphic Control Extension state for the next image descriptor
        int disposalMethod = 0;
        bool hasTransparency = false;
        int transparentIndex = -1;
        float delaySec = 0.1f;

        while (pos < data.Length && frames.Count < maxFrames)
        {
            byte blockType = data[pos++];
            if (blockType == 0x3B) // Trailer
                break;

            if (blockType == 0x21) // Extension
            {
                if (pos >= data.Length) break;
                byte extLabel = data[pos++];
                if (extLabel == 0xF9) // Graphic Control Extension
                {
                    if (pos >= data.Length) break;
                    int blockSize = data[pos++];
                    if (blockSize >= 4 && pos + blockSize <= data.Length)
                    {
                        byte gcePacked = data[pos];
                        disposalMethod = (gcePacked >> 2) & 0x07;
                        hasTransparency = (gcePacked & 0x01) != 0;
                        int delayCs = data[pos + 1] | (data[pos + 2] << 8);
                        // Standard browser behavior: 0 or 1 centisecond clamps to 100ms
                        delaySec = delayCs <= 1 ? 0.1f : delayCs / 100.0f;
                        transparentIndex = data[pos + 3];
                    }
                    pos += blockSize;
                    SkipSubBlocks(data, ref pos);
                }
                else
                {
                    SkipSubBlocks(data, ref pos);
                }
                continue;
            }

            if (blockType == 0x2C) // Image Descriptor
            {
                if (pos + 9 > data.Length) break;
                int left = ReadUInt16LE(data, ref pos);
                int top = ReadUInt16LE(data, ref pos);
                int width = ReadUInt16LE(data, ref pos);
                int height = ReadUInt16LE(data, ref pos);
                byte imgPacked = data[pos++];
                bool hasLct = (imgPacked & 0x80) != 0;
                bool interlaced = (imgPacked & 0x40) != 0;
                int lctSize = 1 << ((imgPacked & 0x07) + 1);

                byte[]? colorTable = globalColorTable;
                if (hasLct)
                {
                    int byteCount = lctSize * 3;
                    if (pos + byteCount > data.Length) break;
                    colorTable = new byte[byteCount];
                    Buffer.BlockCopy(data, pos, colorTable, 0, byteCount);
                    pos += byteCount;
                }

                if (pos >= data.Length) break;
                int minCodeSize = data[pos++];
                byte[] compressed = ReadSubBlocks(data, ref pos);

                if (colorTable == null || width <= 0 || height <= 0 || minCodeSize < 2 || minCodeSize > 11)
                {
                    ResetGce(ref disposalMethod, ref hasTransparency, ref transparentIndex, ref delaySec);
                    continue;
                }

                // Save canvas before drawing if disposal == 3 (Restore to Previous)
                if (disposalMethod == 3)
                {
                    previousCanvas ??= new byte[canvas.Length];
                    Buffer.BlockCopy(canvas, 0, previousCanvas, 0, canvas.Length);
                }

                byte[] indices = DecodeLzw(compressed, minCodeSize, width * height);
                int colorCount = colorTable.Length / 3;

                // Composite frame pixels onto canvas (handling optional interlacing)
                for (int row = 0; row < height; row++)
                {
                    int destRow = interlaced ? MapInterlacedRow(row, height) : row;
                    int cy = top + destRow;
                    if (cy < 0 || cy >= canvasHeight) continue;

                    int srcRowOffset = row * width;
                    int dstRowOffset = cy * canvasWidth;

                    for (int col = 0; col < width; col++)
                    {
                        int cx = left + col;
                        if (cx < 0 || cx >= canvasWidth) continue;

                        int colorIdx = indices[srcRowOffset + col];
                        if (hasTransparency && colorIdx == transparentIndex)
                            continue;

                        if (colorIdx < 0 || colorIdx >= colorCount)
                            continue;

                        int dstPix = (dstRowOffset + cx) * 4;
                        int palOff = colorIdx * 3;
                        canvas[dstPix] = colorTable[palOff];
                        canvas[dstPix + 1] = colorTable[palOff + 1];
                        canvas[dstPix + 2] = colorTable[palOff + 2];
                        canvas[dstPix + 3] = 255;
                    }
                }

                byte[] frameSnapshot = new byte[canvas.Length];
                Buffer.BlockCopy(canvas, 0, frameSnapshot, 0, canvas.Length);
                frames.Add(new DecodedGifFrame
                {
                    RgbaPixels = frameSnapshot,
                    DelaySeconds = Math.Clamp(delaySec, 0.02f, 5.0f)
                });

                // Apply disposal method for the NEXT frame
                if (disposalMethod == 2) // Restore to background (transparent)
                {
                    for (int row = 0; row < height; row++)
                    {
                        int cy = top + row;
                        if (cy < 0 || cy >= canvasHeight) continue;
                        int dstRowOffset = cy * canvasWidth;
                        for (int col = 0; col < width; col++)
                        {
                            int cx = left + col;
                            if (cx < 0 || cx >= canvasWidth) continue;
                            int dstPix = (dstRowOffset + cx) * 4;
                            canvas[dstPix] = 0;
                            canvas[dstPix + 1] = 0;
                            canvas[dstPix + 2] = 0;
                            canvas[dstPix + 3] = 0;
                        }
                    }
                }
                else if (disposalMethod == 3 && previousCanvas != null)
                {
                    Buffer.BlockCopy(previousCanvas, 0, canvas, 0, canvas.Length);
                }

                ResetGce(ref disposalMethod, ref hasTransparency, ref transparentIndex, ref delaySec);
                continue;
            }

            // Unknown/padding byte — stop safely
            break;
        }

        if (frames.Count == 0)
            return null;

        return new DecodedGif
        {
            Width = canvasWidth,
            Height = canvasHeight,
            Frames = frames
        };
    }

    private static void ResetGce(ref int disposalMethod, ref bool hasTransparency, ref int transparentIndex, ref float delaySec)
    {
        disposalMethod = 0;
        hasTransparency = false;
        transparentIndex = -1;
        delaySec = 0.1f;
    }

    private static int ReadUInt16LE(byte[] data, ref int pos)
    {
        int v = data[pos] | (data[pos + 1] << 8);
        pos += 2;
        return v;
    }

    private static void SkipSubBlocks(byte[] data, ref int pos)
    {
        while (pos < data.Length)
        {
            int len = data[pos++];
            if (len == 0) break;
            pos = Math.Min(data.Length, pos + len);
        }
    }

    private static byte[] ReadSubBlocks(byte[] data, ref int pos)
    {
        // First pass: measure total size or stream into MemoryStream
        var chunks = new List<(int Offset, int Len)>();
        int total = 0;
        while (pos < data.Length)
        {
            int len = data[pos++];
            if (len == 0) break;
            int avail = Math.Min(len, data.Length - pos);
            chunks.Add((pos, avail));
            total += avail;
            pos += avail;
        }

        byte[] result = new byte[total];
        int dst = 0;
        foreach (var (offset, len) in chunks)
        {
            Buffer.BlockCopy(data, offset, result, dst, len);
            dst += len;
        }
        return result;
    }

    private static int MapInterlacedRow(int sequentialRow, int height)
    {
        // Pass 1: start 0, step 8; Pass 2: start 4, step 8; Pass 3: start 2, step 4; Pass 4: start 1, step 2
        int pass1 = (height + 7) / 8;
        if (sequentialRow < pass1) return sequentialRow * 8;
        sequentialRow -= pass1;

        int pass2 = (height + 3) / 8;
        if (sequentialRow < pass2) return 4 + sequentialRow * 8;
        sequentialRow -= pass2;

        int pass3 = (height + 1) / 4;
        if (sequentialRow < pass3) return 2 + sequentialRow * 4;
        sequentialRow -= pass3;

        return 1 + sequentialRow * 2;
    }

    private static byte[] DecodeLzw(byte[] compressed, int minCodeSize, int expectedPixels)
    {
        const int MaxStack = 4096;
        int clearCode = 1 << minCodeSize;
        int endCode = clearCode + 1;
        int available = clearCode + 2;
        int codeSize = minCodeSize + 1;
        int codeMask = (1 << codeSize) - 1;
        int oldCode = -1;
        int first = 0;

        int[] prefix = new int[MaxStack];
        byte[] suffix = new byte[MaxStack];
        byte[] pixelStack = new byte[MaxStack + 1];

        for (int i = 0; i < clearCode; i++)
        {
            prefix[i] = 0;
            suffix[i] = (byte)i;
        }

        byte[] pixels = new byte[expectedPixels];
        int outIdx = 0;
        int bitBuf = 0;
        int bitsInBuf = 0;
        int byteIdx = 0;
        int top = 0;

        while (outIdx < expectedPixels)
        {
            if (top == 0)
            {
                while (bitsInBuf < codeSize)
                {
                    if (byteIdx >= compressed.Length)
                        return pixels;
                    bitBuf |= compressed[byteIdx++] << bitsInBuf;
                    bitsInBuf += 8;
                }

                int code = bitBuf & codeMask;
                bitBuf >>= codeSize;
                bitsInBuf -= codeSize;

                if (code == clearCode)
                {
                    codeSize = minCodeSize + 1;
                    codeMask = (1 << codeSize) - 1;
                    available = clearCode + 2;
                    oldCode = -1;
                    continue;
                }

                if (code == endCode)
                    break;

                if (oldCode == -1)
                {
                    if (code >= MaxStack) break;
                    pixelStack[top++] = suffix[code];
                    oldCode = code;
                    first = code;
                    continue;
                }

                int inCode = code;
                if (code >= available)
                {
                    if (code > available) break; // malformed stream guard
                    pixelStack[top++] = (byte)first;
                    code = oldCode;
                }

                while (code >= clearCode)
                {
                    if (code >= MaxStack || top >= MaxStack) break;
                    pixelStack[top++] = suffix[code];
                    code = prefix[code];
                }

                first = suffix[code] & 0xFF;
                if (top < MaxStack)
                    pixelStack[top++] = (byte)first;

                if (available < MaxStack)
                {
                    prefix[available] = oldCode;
                    suffix[available] = (byte)first;
                    available++;
                    if ((available & codeMask) == 0 && available < MaxStack)
                    {
                        codeSize++;
                        codeMask += available;
                    }
                }

                oldCode = inCode;
            }

            top--;
            pixels[outIdx++] = pixelStack[top];
        }

        return pixels;
    }
}

