using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hydronom.Studio.Client.Projects;

namespace Hydronom.Studio.Client.Vehicles;

/// <summary>
/// A vehicle package in memory. The files are kept as JSON, so members that Studio does not edit are saved unchanged.
/// Every state is immutable: an edit replaces the file it touches, which makes undo a list of states.
/// Shipped packages open read-only; <see cref="CopyTo"/> gives an editable package of the user.
/// </summary>
public sealed partial class VehiclePackageDocument
{
    public const string Schema = "hydronom.vehicle-profile.v1", BundleSchema = "hydronom.vehicle-package-bundle.v1", BundleExtension = ".vehicle.json";
    public const string VisualFile = "studio-visual.json", ModelFolder = "model";
    private const int MaxUndo = 200, MaxFiles = 32, MaxBytes = 4 * 1024 * 1024;
    private static readonly string[] Required = ["manifest.json", "identity.json", "physical.json", "actuation.json", "sensors.json", "simulation.json", "safety.json"];
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly LinkedList<IReadOnlyDictionary<string, JsonObject>> _undo = new(), _redo = new();
    private IReadOnlyDictionary<string, JsonObject> _files, _saved;
    private string? _lastEdit;
    private long _lastEditAt;

    private VehiclePackageDocument(string directory, IReadOnlyDictionary<string, JsonObject> files, bool readOnly)
    {
        Directory = directory;
        _files = _saved = files;
        IsReadOnly = readOnly;
    }

    public string Directory { get; }
    public bool IsReadOnly { get; }
    public bool IsDirty => !ReferenceEquals(_files, _saved);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string ProfileId => Text("identity.json", "profileId");
    public string DisplayName => Text("identity.json", "displayName");
    public IEnumerable<string> FileNames => _files.Keys.Order(StringComparer.Ordinal);

    // ---- Open, copy, import, export --------------------------------------------------------------------------
    public static VehiclePackageDocument Open(string directory, bool readOnly)
    {
        var files = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (string file in System.IO.Directory.EnumerateFiles(directory, "*.json"))
        {
            if (new FileInfo(file).Length > MaxBytes || files.Count >= MaxFiles) throw new InvalidDataException($"{Path.GetFileName(file)}: package is too large");
            files[Path.GetFileName(file)] = Parse(File.ReadAllText(file), Path.GetFileName(file));
        }
        Check(files);
        return new(Path.GetFullPath(directory), files, readOnly);
    }

    /// <summary>Writes an independent package with its own identity. The source is not touched.</summary>
    /// <param name="keepDevices">False starts without actuators and sensors.</param>
    public VehiclePackageDocument CopyTo(string root, string displayName, Func<string, bool> taken, bool keepDevices = true)
    {
        displayName = displayName.Trim();
        if (displayName.Length is 0 or > 80) throw new InvalidDataException("Vehicle name must have 1 to 80 characters");
        string stem = Slug(displayName), id = stem;
        for (int n = 2; taken(id) || System.IO.Directory.Exists(Path.Combine(root, id)); n++) id = $"{stem}_{n}";
        string oldProfile = ProfileId, oldVehicle = Text("identity.json", "vehicleId"), vehicle = id.Replace('_', '-');
        var files = _files.ToDictionary(f => f.Key, f => (JsonObject)f.Value.DeepClone(), StringComparer.Ordinal);
        foreach (var file in files.Values)
        {
            if (Value(file["profileId"]) == oldProfile) file["profileId"] = id;
            if (Value(file["vehicleId"]) == oldVehicle) file["vehicleId"] = vehicle;
        }
        files["manifest.json"]["name"] = displayName;
        files["identity.json"]["displayName"] = displayName;
        if (!keepDevices)
        {
            files["identity.json"]["description"] = "";
            files["actuation.json"]["thrusters"] = new JsonArray();
            files["sensors.json"]["sensors"] = new JsonArray();
            files.Remove(VisualFile);
        }
        string target = Path.Combine(root, id);
        var copy = new VehiclePackageDocument(target, files, readOnly: false);
        copy.WriteTo(target);
        string models = Path.Combine(Directory, ModelFolder);
        if (keepDevices && files.ContainsKey(VisualFile) && System.IO.Directory.Exists(models))
        {
            System.IO.Directory.CreateDirectory(Path.Combine(target, ModelFolder));
            foreach (string file in System.IO.Directory.EnumerateFiles(models)) File.Copy(file, Path.Combine(target, ModelFolder, Path.GetFileName(file)));
        }
        return copy;
    }

    /// <summary>One JSON file with all package files. Geometry files are not included.</summary>
    public void Export(string file) => AtomicFile.WriteAllText(file, new JsonObject
    {
        ["schema"] = BundleSchema,
        ["files"] = new JsonObject(_files.Where(f => f.Key != VisualFile).OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value.DeepClone())))
    }.ToJsonString(WriteOptions));

    /// <summary>Reads an exported bundle, or the package that a <c>manifest.json</c> belongs to. The result is read-only until it is copied.</summary>
    public static VehiclePackageDocument Import(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("The file is too large for a vehicle package");
        var bundle = Parse(File.ReadAllText(file), Path.GetFileName(file));
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        if (Value(bundle["schema"]) == Schema) return Open(folder, readOnly: true);
        if (Value(bundle["schema"]) != BundleSchema || bundle["files"] is not JsonObject members || members.Count is 0 or > MaxFiles)
            throw new InvalidDataException("Not a Hydronom vehicle package");
        var files = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, content) in members)
        {
            if (!FileName().IsMatch(name)) throw new InvalidDataException($"'{name}' is not a package file name");
            files[name] = content?.DeepClone() as JsonObject ?? throw new InvalidDataException($"{name} is not an object");
        }
        Check(files);
        return new(folder, files, readOnly: true);
    }

    public void Save()
    {
        if (IsReadOnly) throw new InvalidOperationException("A shipped vehicle package is read-only");
        WriteTo(Directory);
        _saved = _files;
        _lastEdit = null;
    }

    /// <summary>Writes the current state, saved or not. Used for saving and for checking a draft elsewhere.</summary>
    public void WriteTo(string directory)
    {
        foreach (var (name, content) in _files) AtomicFile.WriteAllText(Path.Combine(directory, name), content.ToJsonString(WriteOptions));
    }

    // ---- Reading and editing ---------------------------------------------------------------------------------
    /// <summary>File and path of a section that a package may keep in its own file. The separate file wins, as in the Runtime's loader.</summary>
    public (string File, string Path) Section(string name) => _files.ContainsKey(name + ".json") ? (name + ".json", "") : ("physical.json", name);

    public JsonObject? Read(string file) => _files.GetValueOrDefault(file);

    /// <param name="path">Member names and array positions separated by dots. Empty selects the whole file.</param>
    public JsonNode? Get(string file, string path) => _files.TryGetValue(file, out var node) ? Walk(node, path) : null;

    public int Count(string file, string arrayPath) => (Get(file, arrayPath) as JsonArray)?.Count ?? 0;

    /// <summary>Replaces one member. Quick repeated edits of the same member become one undo step.</summary>
    public void Set(string file, string path, JsonNode? value)
    {
        string edit = $"{file}/{path}";
        Edit(file, path[..Math.Max(0, path.LastIndexOf('.'))], parent =>
        {
            string name = path[(path.LastIndexOf('.') + 1)..];
            if (parent is JsonArray list) list[int.Parse(name)] = value;
            else parent[name] = value;
        }, merge: edit == _lastEdit && Environment.TickCount64 - _lastEditAt < 1500);
        (_lastEdit, _lastEditAt) = (edit, Environment.TickCount64);
    }

    public void Insert(string file, string arrayPath, JsonObject item, int? at = null) => Edit(file, arrayPath, parent =>
    {
        var list = (JsonArray)parent;
        list.Insert(at ?? list.Count, item);
    });

    public void RemoveAt(string file, string arrayPath, int index) => Edit(file, arrayPath, parent => ((JsonArray)parent).RemoveAt(index));

    /// <summary>Replaces or removes a whole file.</summary>
    public void SetFile(string file, JsonObject? content)
    {
        var next = new Dictionary<string, JsonObject>(_files, StringComparer.Ordinal);
        if (content is null) next.Remove(file); else next[file] = content;
        Push(next, false);
    }

    public void Undo() => Travel(_undo, _redo);
    public void Redo() => Travel(_redo, _undo);

    private void Travel(LinkedList<IReadOnlyDictionary<string, JsonObject>> from, LinkedList<IReadOnlyDictionary<string, JsonObject>> to)
    {
        if (from.Last is not { } last) return;
        from.RemoveLast();
        to.AddLast(_files);
        _files = last.Value;
        _lastEdit = null;
    }

    private void Edit(string file, string parentPath, Action<JsonNode> change, bool merge = false)
    {
        if (!_files.TryGetValue(file, out var old)) throw new InvalidDataException($"The package has no {file}");
        var copy = (JsonObject)old.DeepClone();
        change(Walk(copy, parentPath) ?? throw new InvalidDataException($"{file} has no '{parentPath}'"));
        Push(new Dictionary<string, JsonObject>(_files, StringComparer.Ordinal) { [file] = copy }, merge);
    }

    private void Push(IReadOnlyDictionary<string, JsonObject> next, bool merge)
    {
        if (IsReadOnly) throw new InvalidOperationException("A shipped vehicle package is read-only");
        if (!merge)
        {
            _undo.AddLast(_files);
            if (_undo.Count > MaxUndo) _undo.RemoveFirst();
        }
        _redo.Clear();
        _files = next;
        _lastEdit = null;
    }

    private static JsonNode? Walk(JsonNode node, string path)
    {
        JsonNode? at = node;
        foreach (string step in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            at = at switch
            {
                JsonArray list => int.TryParse(step, out int i) && i >= 0 && i < list.Count ? list[i] : null,
                JsonObject o => o[step],
                _ => null
            };
        return at;
    }

    private string Text(string file, string path) => Value(Get(file, path)) ?? "";
    private static string? Value(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static JsonObject Parse(string text, string name) =>
        JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject ?? throw new InvalidDataException($"{name} is not an object");

    private static void Check(IReadOnlyDictionary<string, JsonObject> files)
    {
        if (Required.FirstOrDefault(r => !files.ContainsKey(r)) is { } missing) throw new InvalidDataException($"The package has no {missing}");
        if (Value(files["manifest.json"]["schema"]) is { } schema && schema != Schema) throw new InvalidDataException($"Unknown vehicle package schema '{schema}'");
        if (Value(files["identity.json"]["profileId"]) is not { } id || !ProfileName().IsMatch(id)) throw new InvalidDataException("identity.json has no usable profileId");
    }

    private static string Slug(string name)
    {
        string plain = new(name.Replace('ı', 'i').Replace('İ', 'i').Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        string slug = NotWord().Replace(plain.ToLowerInvariant(), "_").Trim('_');
        return slug.Length == 0 ? "vehicle" : char.IsAsciiDigit(slug[0]) ? "v_" + slug : slug;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*\\.json$")] private static partial Regex FileName();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*$")] private static partial Regex ProfileName();
    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex NotWord();
}
