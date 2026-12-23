using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Re.Vocab.Core;

namespace Rook.Desktop.Sdk;

/// <summary>Share in-flight and visible bitmaps within a window. Only idle images count against
/// the warm cache; eviction must never dispose a bitmap still painted by another tile.</summary>
internal sealed class ArtworkCache
{
    private static readonly ConditionalWeakTable<TopLevel, ArtworkCache> Windows = new();
    private const long IdlePixels = 16 * 1024 * 1024;
    private readonly Dictionary<Key, Entry> _images = [];
    private readonly LinkedList<Entry> _idle = [];
    private long _pixels;
    private bool _closed;

    // A new snapshot can replace a file in place. Share only within the same image revision.
    internal readonly record struct Key(ImageRef Source, int Width, bool Trim)
    {
        public bool Equals(Key other) => ReferenceEquals(Source, other.Source) && Width == other.Width && Trim == other.Trim;
        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Source), Width, Trim);
    }

    internal static ArtworkCache For(TopLevel window) => Windows.GetValue(window, static root =>
    {
        var cache = new ArtworkCache();
        root.Closed += (_, _) =>
        {
            cache._closed = true;
            cache.Trim(0);
        };
        return cache;
    });

    internal sealed record Decoded(Bitmap Bitmap, Rect Content);

    internal sealed class Entry(ArtworkCache owner, Key key)
    {
        internal readonly Key Key = key;
        internal readonly Task<Decoded?> Image = Task.Run(() => Decode(key));
        internal int Users;
        internal LinkedListNode<Entry>? Idle;
        internal long Pixels => (long)Image.Result!.Bitmap.PixelSize.Width * Image.Result.Bitmap.PixelSize.Height;

        internal void Release()
        {
            if (--Users != 0) return;
            // Every borrower awaits Image before releasing, even after a stale rebind.
            if (owner._closed || Image.Result is null)
            {
                owner._images.Remove(Key);
                Image.Result?.Bitmap.Dispose();
                return;
            }
            Idle = owner._idle.AddLast(this);
            owner._pixels += Pixels;
            owner.Trim(IdlePixels);
        }
    }

    internal Entry Acquire(ImageRef source, int width, bool trim)
    {
        var key = new Key(source, width, trim);
        if (!_images.TryGetValue(key, out var entry))
            _images.Add(key, entry = new Entry(this, key));
        else if (entry.Idle is { } node)
        {
            _idle.Remove(node);
            entry.Idle = null;
            _pixels -= entry.Pixels;
        }
        entry.Users++;
        return entry;
    }

    private void Trim(long budget)
    {
        while (_pixels > budget && _idle.First is { Value: var entry })
        {
            _idle.RemoveFirst();
            _images.Remove(entry.Key);
            _pixels -= entry.Pixels;
            entry.Image.Result!.Bitmap.Dispose();
        }
    }

    private static Decoded? Decode(Key key)
    {
        Bitmap? bitmap = null;
        try
        {
            using var file = File.OpenRead(key.Source.Source);
            if (file.Length is <= 0 or > 16 * 1024 * 1024) return null;
            bitmap = Bitmap.DecodeToWidth(file, key.Width);
            var content = key.Trim ? VisibleBounds(bitmap) : new Rect(bitmap.Size);
            if (content.Width > 0) return new Decoded(bitmap, content);
            bitmap.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException)
        {
            bitmap?.Dispose();
            return null;
        }
    }

    // Some store logos are anchored inside a much larger transparent canvas. Scan once on
    // the decode worker, not on every frame. Coordinates passed to DrawImage are in DIPs.
    private static Rect VisibleBounds(Bitmap bitmap)
    {
        if (bitmap.AlphaFormat is null or AlphaFormat.Opaque ||
            (bitmap.Format != PixelFormat.Bgra8888 && bitmap.Format != PixelFormat.Rgba8888))
            return new Rect(bitmap.Size);
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        var left = width;
        var top = height;
        var right = -1;
        var bottom = -1;
        const int block = 32;
        var stride = width * 4;
        var buffer = ArrayPool<byte>.Shared.Rent(stride * block);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            for (var start = 0; start < height; start += block)
            {
                var rows = Math.Min(block, height - start);
                bitmap.CopyPixels(new PixelRect(0, start, width, rows), handle.AddrOfPinnedObject(), buffer.Length, stride);
                for (var row = 0; row < rows; row++)
                {
                    var offset = row * stride + 3;
                    var first = 0;
                    while (first < width && buffer[offset + first * 4] < 8) first++;
                    if (first == width) continue;
                    var last = width - 1;
                    while (last > first && buffer[offset + last * 4] < 8) last--;
                    left = Math.Min(left, first);
                    right = Math.Max(right, last);
                    top = Math.Min(top, start + row);
                    bottom = start + row;
                }
            }
        }
        finally
        {
            handle.Free();
            ArrayPool<byte>.Shared.Return(buffer);
        }
        if (right < left) return default;
        var dx = bitmap.Size.Width / width;
        var dy = bitmap.Size.Height / height;
        return new Rect(left * dx, top * dy, (right - left + 1) * dx, (bottom - top + 1) * dy);
    }
}
