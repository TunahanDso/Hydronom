using System.Runtime.InteropServices;

namespace Hydronom.Studio.Client.Visualization;

/// <summary>
/// Abstraction over the native <c>hydronom_viz_ffi</c> C-ABI entry points so lifecycle,
/// concurrency, error-recovery, and replay-reset guarantees are directly testable both with
/// deterministic fault-injecting doubles and against the real compiled Rust library (HYD-Z02).
/// </summary>
public interface INativeVizBackend
{
    uint GetAbiVersion();
    IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb);
    int Resize(IntPtr ctx, uint width, uint height);
    int ApplyDelta(IntPtr ctx, byte[] json, nuint size);
    int RenderFrame(IntPtr ctx, byte[] pixels, nuint size);
    int GetStats(IntPtr ctx, out VizNativeFrameStats stats);
    void Destroy(IntPtr ctx);

    // Additive ABI v1 entry points. A backend without them reports "not supported" and the scene keeps its defaults.
    int SetView(IntPtr ctx, in VizNativeView view) => NotSupported;
    int SetVehicleModel(IntPtr ctx, byte[] json, nuint size) => NotSupported;
    int SetTrail(IntPtr ctx, double[] xyz, nuint count) => NotSupported;
    int SetTerrain(IntPtr ctx, SceneGround ground) => NotSupported;
    int SetPaths(IntPtr ctx, uint slot, byte[] json, nuint size) => NotSupported;
    /// <summary>The whole land of a river basin. Empty arrays take it away again.</summary>
    int SetLand(IntPtr ctx, byte[] land, byte[] works) => NotSupported;
    int SetWeather(IntPtr ctx, byte[] json) => NotSupported;
    int Project(IntPtr ctx, double x, double y, double z, double[] pixel) => NotSupported;
    int Unproject(IntPtr ctx, double px, double py, double planeZ, double[] world) => NotSupported;
    int Ray(IntPtr ctx, double px, double py, double[] startAndDirection) => NotSupported;
    int PickVehicle(IntPtr ctx, double px, double py, double[] world) => NotSupported;
    string AdapterName() => string.Empty;
    /// <summary>Writes a JSON report on a glTF file. Needs no context.</summary>
    nint InspectMesh(byte[] utf8Path, byte[] report) => NotSupported;

    public const int NotSupported = int.MinValue;
}

/// <summary>
/// Production P/Invoke backend bound to the native Rust <c>hydronom_viz_ffi</c> C-ABI library.
/// </summary>
public sealed class PInvokeNativeVizBackend : INativeVizBackend
{
    public const string LibraryName = "hydronom_viz_ffi";

    public static PInvokeNativeVizBackend Shared { get; } = new();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint viz_abi_version();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr viz_create(uint abi, uint width, uint height, uint maxVramMb);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_resize(IntPtr ctx, uint width, uint height);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_apply_delta(IntPtr ctx, byte[] json, nuint size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_render_frame(IntPtr ctx, [Out] byte[] pixels, nuint size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_get_stats(IntPtr ctx, out VizNativeFrameStats stats);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void viz_destroy(IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_view(IntPtr ctx, in VizNativeView view);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_vehicle_model(IntPtr ctx, byte[] json, nuint size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_trail(IntPtr ctx, double[] xyz, nuint count);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_terrain(IntPtr ctx, double minX, double minY, double stepM, uint columns, uint rows, float[] heights);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_paths(IntPtr ctx, uint slot, byte[] json, nuint size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_land(IntPtr ctx, byte[] land, nuint landSize, byte[] works, nuint worksSize);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_set_weather(IntPtr ctx, byte[] json, nuint size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_project(IntPtr ctx, double x, double y, double z, [Out] double[] pixel);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_unproject(IntPtr ctx, double px, double py, double planeZ, [Out] double[] world);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_ray(IntPtr ctx, double px, double py, [Out] double[] startAndDirection);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int viz_pick_vehicle(IntPtr ctx, double px, double py, [Out] double[] world);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint viz_adapter_name([Out] byte[] utf8, nuint capacity);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint viz_inspect_mesh(byte[] path, nuint length, [Out] byte[] report, nuint capacity);

    public uint GetAbiVersion() => viz_abi_version();
    public IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb) => viz_create(abiVersion, width, height, maxVramMb);
    public int Resize(IntPtr ctx, uint width, uint height) => viz_resize(ctx, width, height);
    public int ApplyDelta(IntPtr ctx, byte[] json, nuint size) => viz_apply_delta(ctx, json, size);
    public int RenderFrame(IntPtr ctx, byte[] pixels, nuint size) => viz_render_frame(ctx, pixels, size);
    public int GetStats(IntPtr ctx, out VizNativeFrameStats stats) => viz_get_stats(ctx, out stats);
    public void Destroy(IntPtr ctx) => viz_destroy(ctx);
    public int SetView(IntPtr ctx, in VizNativeView view) => viz_set_view(ctx, in view);
    public int SetVehicleModel(IntPtr ctx, byte[] json, nuint size) => viz_set_vehicle_model(ctx, json, size);
    public int SetTrail(IntPtr ctx, double[] xyz, nuint count) => viz_set_trail(ctx, xyz, count);
    public int SetTerrain(IntPtr ctx, SceneGround g) => viz_set_terrain(ctx, g.MinX, g.MinY, g.StepM, (uint)g.Columns, (uint)g.Rows, g.HeightsM);
    public int SetPaths(IntPtr ctx, uint slot, byte[] json, nuint size) => viz_set_paths(ctx, slot, json, size);
    public int SetLand(IntPtr ctx, byte[] land, byte[] works) => viz_set_land(ctx, land, (nuint)land.Length, works, (nuint)works.Length);
    public int SetWeather(IntPtr ctx, byte[] json) => viz_set_weather(ctx, json, (nuint)json.Length);
    public int Project(IntPtr ctx, double x, double y, double z, double[] pixel) => viz_project(ctx, x, y, z, pixel);
    public int Unproject(IntPtr ctx, double px, double py, double planeZ, double[] world) => viz_unproject(ctx, px, py, planeZ, world);

    public int Ray(IntPtr ctx, double px, double py, double[] startAndDirection) => viz_ray(ctx, px, py, startAndDirection);
    public int PickVehicle(IntPtr ctx, double px, double py, double[] world) => viz_pick_vehicle(ctx, px, py, world);

    public nint InspectMesh(byte[] utf8Path, byte[] report) => viz_inspect_mesh(utf8Path, (nuint)utf8Path.Length, report, (nuint)report.Length);

    public string AdapterName()
    {
        var buffer = new byte[256];
        return System.Text.Encoding.UTF8.GetString(buffer, 0, (int)viz_adapter_name(buffer, (nuint)buffer.Length));
    }
}

/// <summary>
/// Thread-safe, persistent lifecycle manager for the Rust <c>hydronom_viz_ffi</c> scene context (HYD-Z02).
/// - Reuses a single native <c>VizContext</c> handle across frames instead of creating/destroying per frame.
/// - Serializes all native handle access (<c>Create</c>, <c>Resize</c>, <c>ApplyDelta</c>, <c>RenderFrame</c>,
///   <c>ResetContext</c>, <c>Dispose</c>) under a private lock so window close or stream switches can never
///   cause use-after-free or double-free.
/// - Automatically destroys and resets the native context on render/delta failure so a broken graphics
///   context never poisons subsequent frames or disrupts the independent Runtime process.
/// </summary>
public sealed class PersistentNativeVizRenderer : IDisposable
{
    private readonly object _sync = new();
    private readonly INativeVizBackend _backend;
    private readonly uint _maxVramMb;
    private readonly uint _expectedAbiVersion;

    private IntPtr _ctx = IntPtr.Zero;
    private int _width;
    private int _height;
    private bool _disposed;
    private VizNativeFrameStats _lastStats;
    private bool _gpuDiagnosticFallbackActive;
    private string _lastDiagnosticMessage = string.Empty;

    public PersistentNativeVizRenderer(
        int width,
        int height,
        uint maxVramMb = 128,
        INativeVizBackend? backend = null,
        uint expectedAbiVersion = StudioViewportLifecycleHost.ExpectedAbiVersion)
    {
        if (width <= 0 || width > 8192) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0 || height > 8192) throw new ArgumentOutOfRangeException(nameof(height));
        if (maxVramMb == 0) throw new ArgumentOutOfRangeException(nameof(maxVramMb));

        _width = width;
        _height = height;
        _maxVramMb = maxVramMb;
        _expectedAbiVersion = expectedAbiVersion;
        _backend = backend ?? PInvokeNativeVizBackend.Shared;
    }

    public int Width { get { lock (_sync) return _width; } }
    public int Height { get { lock (_sync) return _height; } }
    public bool IsContextActive { get { lock (_sync) return _ctx != IntPtr.Zero; } }
    public bool IsDisposed { get { lock (_sync) return _disposed; } }
    public long CreateCount { get { lock (_sync) return _createCount; } }
    public long DestroyCount { get { lock (_sync) return _destroyCount; } }
    public long RenderCount { get { lock (_sync) return _renderCount; } }
    public long ErrorResetCount { get { lock (_sync) return _errorResetCount; } }
    public VizNativeFrameStats LastStats { get { lock (_sync) return _lastStats; } }
    public bool IsGpuDiagnosticFallbackActive { get { lock (_sync) return _gpuDiagnosticFallbackActive; } }
    public string LastDiagnosticMessage { get { lock (_sync) return _lastDiagnosticMessage; } }

    private VizNativeView? _view;
    private byte[]? _modelJson;
    private IReadOnlyList<byte[]> _models = [];
    private SceneGround? _ground;
    private readonly byte[]?[] _paths = new byte[]?[PathSlots];
    private readonly bool[] _pathsPending = new bool[PathSlots];
    private bool _modelsPending, _groundPending, _landPending, _weatherPending;
    private SceneLand? _land;
    private byte[]? _weather;
    private double[] _trail = [];
    private int _trailCount;
    private bool _modelPending, _trailPending;

    /// <summary>Operator camera and visual layers. Kept across native context resets.</summary>
    public void SetView(in VizNativeView view) { lock (_sync) _view = view; }

    /// <summary>Vehicle geometry declared by the profile. Kept across native context resets.</summary>
    public void SetVehicleModel(byte[] utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        lock (_sync) { _modelJson = utf8Json; _modelPending = true; }
    }

    /// <summary>Lists of paths that a scene can replace separately.</summary>
    public const int PathSlots = 4;

    /// <summary>Geometry of further vehicles, each with its own profile id. Kept across native context resets.</summary>
    public void SetVehicleModels(IReadOnlyList<byte[]> utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        lock (_sync) if (!ReferenceEquals(utf8Json, _models)) (_models, _modelsPending) = (utf8Json, true);
    }

    public void SetGround(SceneGround ground)
    {
        ArgumentNullException.ThrowIfNull(ground);
        if (ground.HeightsM.Length != ground.Columns * ground.Rows) throw new ArgumentException("The grid needs one height for each point.", nameof(ground));
        lock (_sync) if (!ReferenceEquals(ground, _ground)) (_ground, _groundPending) = (ground, true);
    }

    /// <summary>Land of a river basin with its bridges, roads and houses. It takes the place of the ground. Null takes it away.</summary>
    public void SetLand(SceneLand? land)
    {
        lock (_sync) if (!ReferenceEquals(land, _land)) (_land, _landPending) = (land, true);
    }

    /// <summary>Rain, clouds, water level and flow over the land, as UTF-8 JSON.</summary>
    public void SetWeather(byte[] utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        lock (_sync) if (!ReferenceEquals(utf8Json, _weather)) (_weather, _weatherPending) = (utf8Json, true);
    }

    /// <summary>Coloured paths as a UTF-8 JSON array. The same array again changes nothing.</summary>
    public void SetPaths(int slot, byte[] utf8Json)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        lock (_sync) if (!ReferenceEquals(utf8Json, _paths[slot])) (_paths[slot], _pathsPending[slot]) = (utf8Json, true);
    }

    /// <summary>Recorded path as consecutive x,y,z values. The array must not be modified afterwards.</summary>
    public void SetTrail(double[] xyz)
    {
        ArgumentNullException.ThrowIfNull(xyz);
        if (xyz.Length % 3 != 0) throw new ArgumentException("Trail needs x,y,z triples.", nameof(xyz));
        lock (_sync) { _trail = xyz; _trailCount = xyz.Length / 3; _trailPending = true; }
    }

    /// <summary>Intersects a viewport pixel with the horizontal plane at <paramref name="planeZ"/>.</summary>
    public bool TryUnproject(double px, double py, double planeZ, out double x, out double y) =>
        TryMap((ctx, pair) => _backend.Unproject(ctx, px, py, planeZ, pair), out x, out y);

    public bool TryProject(double worldX, double worldY, double worldZ, out double px, out double py) =>
        TryMap((ctx, pair) => _backend.Project(ctx, worldX, worldY, worldZ, pair), out px, out py);

    /// <summary>Line of sight through a pixel.</summary>
    public SceneRay? Ray(double px, double py)
    {
        var v = new double[6];
        lock (_sync) if (_ctx == IntPtr.Zero || _backend.Ray(_ctx, px, py, v) != 0) return null;
        return new(new(v[0], v[1], v[2]), new(v[3], v[4], v[5]));
    }

    /// <summary>Point of the drawn vehicle under a pixel.</summary>
    public Hydronom.Contracts.Vector3SiV1? PickVehicle(double px, double py)
    {
        var v = new double[3];
        lock (_sync) return _ctx != IntPtr.Zero && _backend.PickVehicle(_ctx, px, py, v) == 0 ? new(v[0], v[1], v[2]) : null;
    }

    public string AdapterName() => _backend.AdapterName();

    private bool TryMap(Func<IntPtr, double[], int> map, out double a, out double b)
    {
        var pair = new double[2];
        bool ok;
        lock (_sync) ok = _ctx != IntPtr.Zero && map(_ctx, pair) == 0;
        (a, b) = (pair[0], pair[1]);
        return ok && double.IsFinite(a) && double.IsFinite(b);
    }

    private int ApplyOperatorStateLocked()
    {
        if (_modelPending && _modelJson is { } model)
        {
            int code = _backend.SetVehicleModel(_ctx, model, (nuint)model.Length);
            if (code is not (0 or INativeVizBackend.NotSupported)) return code;
            _modelPending = false;
        }
        if (_modelsPending)
        {
            foreach (byte[] more in _models)
                if (_backend.SetVehicleModel(_ctx, more, (nuint)more.Length) is not (0 or INativeVizBackend.NotSupported) and var code) return code;
            _modelsPending = false;
        }
        if (_groundPending && _ground is { } ground)
        {
            if (_backend.SetTerrain(_ctx, ground) is not (0 or INativeVizBackend.NotSupported) and var code) return code;
            _groundPending = false;
        }
        if (_landPending)
        {
            if (_backend.SetLand(_ctx, _land?.LandUtf8 ?? [], _land?.WorksUtf8 ?? []) is not (0 or INativeVizBackend.NotSupported) and var code) return code;
            _landPending = false;
        }
        if (_weatherPending && _weather is { } weather)
        {
            if (_backend.SetWeather(_ctx, weather) is not (0 or INativeVizBackend.NotSupported) and var code) return code;
            _weatherPending = false;
        }
        for (int slot = 0; slot < PathSlots; slot++)
        {
            if (!_pathsPending[slot] || _paths[slot] is not { } paths) continue;
            if (_backend.SetPaths(_ctx, (uint)slot, paths, (nuint)paths.Length) is not (0 or INativeVizBackend.NotSupported) and var code) return code;
            _pathsPending[slot] = false;
        }
        if (_trailPending)
        {
            int code = _backend.SetTrail(_ctx, _trail, (nuint)_trailCount);
            if (code is not (0 or INativeVizBackend.NotSupported)) return code;
            _trailPending = false;
        }
        if (_view is { } view)
        {
            int code = _backend.SetView(_ctx, in view);
            if (code is not (0 or INativeVizBackend.NotSupported)) return code;
        }
        return 0;
    }

    private long _createCount;
    private long _destroyCount;
    private long _renderCount;
    private long _errorResetCount;

    /// <summary>
    /// Applies a UTF-8 <c>VizSceneDeltaV1</c> JSON payload and renders an RGBA8 frame using the
    /// persistent native Rust context. Returns a detached copy of the RGBA8 frame buffer.
    /// </summary>
    public byte[] RenderFrame(byte[] utf8DeltaJson)
    {
        var frameCopy = new byte[checked(Width * Height * 4)];
        RenderFrameInto(utf8DeltaJson, frameCopy);
        return frameCopy;
    }

    /// <summary>
    /// Non-throwing render path for Studio diagnostic fallback: returns <c>false</c> with a clear
    /// diagnostic message when GPU/FFI is unavailable instead of terminating the Studio process.
    /// </summary>
    public bool TryRenderFrameInto(byte[] utf8DeltaJson, byte[] destinationRgba, out string diagnosticMessage)
    {
        try
        {
            RenderFrameInto(utf8DeltaJson, destinationRgba);
            lock (_sync)
            {
                _gpuDiagnosticFallbackActive = false;
                _lastDiagnosticMessage = string.Empty;
            }
            diagnosticMessage = string.Empty;
            return true;
        }
        catch (ObjectDisposedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException or IOException)
        {
            string msg = $"GPU/Renderer unavailable — Diagnostic mode active: {ex.Message}";
            lock (_sync)
            {
                _gpuDiagnosticFallbackActive = true;
                _lastDiagnosticMessage = msg;
            }
            diagnosticMessage = msg;
            return false;
        }
    }

    /// <summary>
    /// Applies a UTF-8 <c>VizSceneDeltaV1</c> JSON payload and writes the rendered RGBA8 pixels
    /// directly into <paramref name="destinationRgba"/> with zero per-frame Large Object Heap allocation.
    /// </summary>
    public void RenderFrameInto(byte[] utf8DeltaJson, byte[] destinationRgba)
    {
        if (utf8DeltaJson is null || utf8DeltaJson.Length == 0)
            throw new ArgumentException("Scene delta JSON payload must be non-empty.", nameof(utf8DeltaJson));
        if (destinationRgba is null)
            throw new ArgumentNullException(nameof(destinationRgba));

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            int requiredBytes = checked(_width * _height * 4);
            if (destinationRgba.Length < requiredBytes)
            {
                throw new ArgumentException(
                    $"Destination RGBA buffer ({destinationRgba.Length} bytes) is smaller than required {requiredBytes} bytes ({_width}x{_height}x4).",
                    nameof(destinationRgba));
            }

            EnsureContextLocked();

            int code;
            try
            {
                code = ApplyOperatorStateLocked();
                if (code == 0) code = _backend.ApplyDelta(_ctx, utf8DeltaJson, (nuint)utf8DeltaJson.Length);
                if (code == 0)
                {
                    code = _backend.RenderFrame(_ctx, destinationRgba, (nuint)requiredBytes);
                }
            }
            catch
            {
                ResetAfterErrorLocked();
                throw;
            }

            if (code != 0)
            {
                ResetAfterErrorLocked();
                throw new IOException($"Native render failed ({code})");
            }

            if (_backend.GetStats(_ctx, out var stats) == 0)
            {
                _lastStats = stats;
            }

            _renderCount++;
        }
    }

    /// <summary>
    /// Resizes the active native surface (or updates target dimensions for the next lazy creation).
    /// Destroys and resets the context if native resize fails.
    /// </summary>
    public void Resize(int newWidth, int newHeight)
    {
        if (newWidth <= 0 || newWidth > 8192) throw new ArgumentOutOfRangeException(nameof(newWidth));
        if (newHeight <= 0 || newHeight > 8192) throw new ArgumentOutOfRangeException(nameof(newHeight));

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (newWidth == _width && newHeight == _height)
            {
                return;
            }

            if (_ctx != IntPtr.Zero)
            {
                int code = _backend.Resize(_ctx, (uint)newWidth, (uint)newHeight);
                if (code != 0)
                {
                    ResetAfterErrorLocked();
                    throw new IOException($"Native viz_resize failed ({code}) for {newWidth}x{newHeight}.");
                }
            }

            _width = newWidth;
            _height = newHeight;
        }
    }

    /// <summary>
    /// Safely releases the current native scene context so replay switches, stream resets, or
    /// live/local SIL transitions start cleanly without stale scene state. Safe to call when disposed.
    /// </summary>
    public void ResetContext()
    {
        lock (_sync)
        {
            DestroyContextLocked();
        }
    }

    /// <summary>
    /// Idempotently destroys the persistent native context and prevents any further native calls.
    /// Synchronized with in-flight renders so window closure never causes use-after-free or double-free.
    /// </summary>
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DestroyContextLocked();
        }
    }

    private void EnsureContextLocked()
    {
        if (_ctx != IntPtr.Zero)
        {
            return;
        }

        uint actualAbi = _backend.GetAbiVersion();
        if (actualAbi != _expectedAbiVersion)
        {
            throw new InvalidOperationException(
                $"Native viz ABI version mismatch: expected v{_expectedAbiVersion}, got v{actualAbi}.");
        }

        IntPtr created = _backend.Create(_expectedAbiVersion, (uint)_width, (uint)_height, _maxVramMb);
        if (created == IntPtr.Zero)
        {
            throw new InvalidOperationException("Cannot initialize viz ABI");
        }

        _ctx = created;
        _modelPending = _modelJson is not null;
        _trailPending = _trailCount > 0;
        _modelsPending = _models.Count > 0;
        _groundPending = _ground is not null;
        (_landPending, _weatherPending) = (_land is not null, _weather is not null);
        for (int slot = 0; slot < PathSlots; slot++) _pathsPending[slot] = _paths[slot] is not null;
        _createCount++;
    }

    private void ResetAfterErrorLocked()
    {
        _errorResetCount++;
        DestroyContextLocked();
    }

    private void DestroyContextLocked()
    {
        if (_ctx == IntPtr.Zero)
        {
            return;
        }

        IntPtr handle = _ctx;
        _ctx = IntPtr.Zero;
        _destroyCount++;
        _backend.Destroy(handle);
    }
}
