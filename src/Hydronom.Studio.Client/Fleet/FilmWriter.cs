using System.Runtime.InteropServices;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>
/// Writes an MP4 file with the H.264 encoder that is part of Windows (Media Foundation). Nothing has to be installed.
/// The file gets its final name only after the encoder has finished it, so a broken film never looks like a complete one.
/// Not thread safe: one thread writes all pictures.
/// </summary>
public sealed unsafe class FilmWriter : IDisposable
{
    private readonly string _file, _partial;
    private readonly int _stream;
    private readonly long _step;
    private nint _writer;
    private bool _finished;

    /// <summary>False where there is no Media Foundation: outside Windows, and on Windows editions without the media feature pack.</summary>
    public static bool IsAvailable => OperatingSystem.IsWindows() && NativeLibrary.TryLoad("mfreadwrite.dll", out _);

    /// <param name="width">Even number of pixels.</param>
    /// <param name="height">Even number of pixels.</param>
    /// <exception cref="IOException">The encoder cannot be used or the file exists.</exception>
    public FilmWriter(string file, int width, int height, int fps, int bitsPerSecond = 0)
    {
        if (!IsAvailable) throw new IOException("This computer has no video encoder of Windows");
        if (width < 64 || height < 64 || width % 2 != 0 || height % 2 != 0) throw new ArgumentException($"A film cannot have {width} x {height} pixels");
        if (fps is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(fps));
        if (File.Exists(file)) throw new IOException($"{file} already exists");
        (_file, _partial, Width, Height, Fps) = (Path.GetFullPath(file), Path.ChangeExtension(Path.GetFullPath(file), ".partial.mp4"), width, height, fps);
        _step = 10_000_000L / fps;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        if (bitsPerSecond <= 0) bitsPerSecond = (int)Math.Clamp(width * (long)height * fps * 0.11, 1_000_000, 40_000_000);
        Check(MFStartup(0x00020070, 1), "MFStartup");
        nint target = 0, source = 0;
        try
        {
            Check(MFCreateSinkWriterFromURL(_partial, 0, 0, out _writer), "H.264 file");
            target = Type(H264, width, height, fps);
            SetU32(target, AvgBitrate, (uint)bitsPerSecond);
            int stream;
            Check(((delegate* unmanaged<nint, nint, int*, int>)Slot(_writer, 3))(_writer, target, &stream), "AddStream");
            _stream = stream;
            source = Type(Rgb32, width, height, fps);
            SetU32(source, DefaultStride, (uint)(width * 4));
            Check(((delegate* unmanaged<nint, int, nint, nint, int>)Slot(_writer, 4))(_writer, _stream, source, 0), "SetInputMediaType");
            Check(((delegate* unmanaged<nint, int>)Slot(_writer, 5))(_writer), "BeginWriting");
        }
        catch
        {
            Release(ref _writer);
            MFShutdown();
            if (File.Exists(_partial)) File.Delete(_partial);
            throw;
        }
        finally
        {
            Release(ref target);
            Release(ref source);
        }
    }

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public int Frames { get; private set; }

    /// <summary>Adds one picture: rows from the top, four bytes for each pixel in the order blue, green, red, unused.</summary>
    public void Add(ReadOnlySpan<byte> bgra)
    {
        ObjectDisposedException.ThrowIf(_writer == 0, this);
        int bytes = Width * Height * 4;
        if (bgra.Length < bytes) throw new ArgumentException("The picture is too small");
        nint buffer = 0, sample = 0;
        try
        {
            Check(MFCreateMemoryBuffer(bytes, out buffer), "MFCreateMemoryBuffer");
            byte* data;
            Check(((delegate* unmanaged<nint, byte**, int*, int*, int>)Slot(buffer, 3))(buffer, &data, null, null), "Lock");
            bgra[..bytes].CopyTo(new Span<byte>(data, bytes));
            Check(((delegate* unmanaged<nint, int>)Slot(buffer, 4))(buffer), "Unlock");
            Check(((delegate* unmanaged<nint, int, int>)Slot(buffer, 6))(buffer, bytes), "SetCurrentLength");
            Check(MFCreateSample(out sample), "MFCreateSample");
            Check(((delegate* unmanaged<nint, nint, int>)Slot(sample, 42))(sample, buffer), "AddBuffer");
            Check(((delegate* unmanaged<nint, long, int>)Slot(sample, 36))(sample, Frames * 10_000_000L / Fps), "SetSampleTime");
            Check(((delegate* unmanaged<nint, long, int>)Slot(sample, 38))(sample, _step), "SetSampleDuration");
            Check(((delegate* unmanaged<nint, int, nint, int>)Slot(_writer, 6))(_writer, _stream, sample), "WriteSample");
            Frames++;
        }
        finally
        {
            Release(ref sample);
            Release(ref buffer);
        }
    }

    /// <summary>Waits for the encoder and gives the file its name.</summary>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_writer == 0, this);
        if (Frames == 0) throw new IOException("The film has no picture");
        Check(((delegate* unmanaged<nint, int>)Slot(_writer, 11))(_writer), "Finalize");
        Release(ref _writer);
        File.Move(_partial, _file);
        _finished = true;
        MFShutdown();
    }

    public void Dispose()
    {
        if (_finished || _writer == 0) return;
        Release(ref _writer);
        MFShutdown();
        try { File.Delete(_partial); } catch (IOException) { } // An unfinished file keeps the name that says so.
    }

    // ---- Media Foundation ------------------------------------------------------------------------------------------

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
        Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
        PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), Video = new("73646976-0000-0010-8000-00aa00389b71"),
        H264 = new("34363248-0000-0010-8000-00aa00389b71"), Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");

    private static nint Type(Guid format, int width, int height, int fps)
    {
        Check(MFCreateMediaType(out nint type), "MFCreateMediaType");
        SetGuid(type, MajorType, Video);
        SetGuid(type, SubType, format);
        SetU32(type, Interlace, 2);
        SetU64(type, FrameSize, (ulong)width << 32 | (uint)height);
        SetU64(type, FrameRate, (ulong)fps << 32 | 1);
        SetU64(type, PixelAspect, 1UL << 32 | 1);
        return type;
    }

    private static void SetU32(nint a, Guid key, uint value) => Check(((delegate* unmanaged<nint, Guid*, uint, int>)Slot(a, 21))(a, &key, value), "SetUINT32");
    private static void SetU64(nint a, Guid key, ulong value) => Check(((delegate* unmanaged<nint, Guid*, ulong, int>)Slot(a, 22))(a, &key, value), "SetUINT64");
    private static void SetGuid(nint a, Guid key, Guid value) => Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Slot(a, 24))(a, &key, &value), "SetGUID");

    /// <summary>Entry of the method table of a COM object, counted as in the Windows headers.</summary>
    private static nint Slot(nint com, int index) => (*(nint**)com)[index];

    private static void Release(ref nint com)
    {
        if (com != 0) Marshal.Release(com);
        com = 0;
    }

    private static void Check(int result, string step)
    {
        if (result < 0) throw new IOException($"The video encoder of Windows failed in {step} (0x{result:X8})");
    }

    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateSample(out nint sample);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMemoryBuffer(int bytes, out nint buffer);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int MFCreateSinkWriterFromURL(string url, nint stream, nint attributes, out nint writer);
}
