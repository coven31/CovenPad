using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using CovenPad.Core.Models;

namespace CovenPad.Desktop.Services;

/// <summary>One writer under the capture lock. Published JPEG bytes are immutable while responses are in flight.</summary>
internal sealed class DesktopFrameEncoder : IDisposable
{
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Jpeg.Guid);
    private readonly MemoryStream _encoded = new();
    private readonly byte[] _block = new byte[64 * 1024];
    private byte[] _previous = [];
    private Bitmap? _scaled;
    private Graphics? _graphics;
    private DesktopFrame? _frame;
    private int _quality;

    public DesktopFrame Encode(Bitmap source, string monitor, DesktopPoint? cursor, int maxEdge, int quality)
    {
        var image = Scale(source, maxEdge);
        var canReuse = _frame is not null && _frame.Monitor == monitor && _quality == quality &&
                       source.Width == _frame.Width && source.Height == _frame.Height;
        if (SamePixels(image, canReuse))
            return _frame! with { Cursor = cursor };

        _frame = null;
        _quality = quality;
        _encoded.SetLength(0);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        image.Save(_encoded, Jpeg, parameters);
        return _frame = new DesktopFrame(_encoded.ToArray(), source.Width, source.Height, cursor, Guid.NewGuid(), monitor);
    }

    private Bitmap Scale(Bitmap source, int maxEdge)
    {
        var scale = (double)maxEdge / Math.Max(source.Width, source.Height);
        if (scale >= 1)
        {
            if (_scaled != null) ResetScaled();
            return source;
        }
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        if (_scaled?.Width != width || _scaled.Height != height)
        {
            ResetScaled();
            _scaled = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            _graphics = Graphics.FromImage(_scaled);
            _graphics.InterpolationMode = InterpolationMode.Bilinear;
            _graphics.CompositingMode = CompositingMode.SourceCopy;
        }
        _graphics!.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
        return _scaled;
    }

    // Compare the exact pixels that will be encoded. Once a difference is found, copy the remainder once.
    private bool SamePixels(Bitmap image, bool compare)
    {
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var size = checked(data.Stride * image.Height);
            if (size <= 0) return false;
            if (_previous.Length != size)
            {
                _previous = new byte[size];
                compare = false;
            }
            for (var offset = 0; offset < size; offset += _block.Length)
            {
                if (compare)
                {
                    var count = Math.Min(_block.Length, size - offset);
                    Marshal.Copy(data.Scan0 + offset, _block, 0, count);
                    if (_block.AsSpan(0, count).SequenceEqual(_previous.AsSpan(offset, count))) continue;
                }
                Marshal.Copy(data.Scan0 + offset, _previous, offset, size - offset);
                return false;
            }
            return true;
        }
        finally { image.UnlockBits(data); }
    }

    private void ResetScaled()
    {
        _graphics?.Dispose();
        _scaled?.Dispose();
        _graphics = null;
        _scaled = null;
        _frame = null;
    }

    public void Dispose()
    {
        ResetScaled();
        _encoded.Dispose();
        _previous = [];
    }
}
