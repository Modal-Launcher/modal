using System.IO.Compression;
using System.Text;
using Modal.Core.Util;

namespace Modal.Core.Modules;

/// <summary>
/// A module as read from a .modalmodule file, a folder (developer mode) or Modal's own copy, with its module.sig if it
/// has one (<see cref="ModuleSignature"/>).
/// </summary>
public sealed record ModuleSource(ModuleManifest Manifest, string Code, string? DevFolder = null, string? Signature = null)
{
    public bool IsDev => DevFolder is not null;

    /// <summary>
    /// Its module.json exactly as the file was, which is what a signature covers and what Modal keeps (never rewritten
    /// from <see cref="Manifest"/>). Null for one made in code, which can't be signed.
    /// </summary>
    public string? ManifestJson { get; init; }

    /// <summary>Its other files (<see cref="ModuleManifest.Files"/>), in the order module.json names them.</summary>
    public IReadOnlyList<KeyValuePair<string, byte[]>> Files { get; init; } = Array.Empty<KeyValuePair<string, byte[]>>();

    public byte[]? File(string name) => Files.FirstOrDefault(f => f.Key == name).Value;

    /// <summary>Its fingerprint: what a signature is made over, and what a withdrawn one names.</summary>
    public string Fingerprint => ModuleSignature.Fingerprint(this);

    /// <summary>The same module to the last byte: id, version, code and files.</summary>
    public bool IsSameAs(ModuleSource other) => Manifest.Id == other.Manifest.Id && Manifest.Version == other.Manifest.Version && Code == other.Code
        && Files.Count == other.Files.Count && Files.Zip(other.Files).All(p => p.First.Key == p.Second.Key && p.First.Value.AsSpan().SequenceEqual(p.Second.Value));
}

/// <summary>
/// The modules added to Modal: each one's module.json, main.js and the other files its module.json names under
/// modules/&lt;id&gt;, and its module.sig if it was signed (nothing else in a package is ever unpacked), and the data it keeps under module-data/&lt;id&gt;.json.
/// </summary>
public sealed class ModuleStore
{
    public const string Extension = ".modalmodule";

    /// <summary>Bigger than any module needs; a bigger file is something else.</summary>
    private const long MaxPackageBytes = 10 * 1024 * 1024;
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxCodeBytes = 512 * 1024;
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxFilesBytes = 8 * 1024 * 1024;

    private readonly string _root;
    private readonly string _data;

    public ModuleStore(ModalPaths paths)
    {
        _root = Path.Combine(paths.Root, "modules");
        _data = Path.Combine(paths.Root, "module-data");
    }

    public static bool IsPackage(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The modules added (one that can't be read any more is left out).</summary>
    public IReadOnlyList<ModuleSource> LoadAll()
    {
        var list = new List<ModuleSource>();
        if (!Directory.Exists(_root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(_root))
        {
            try
            {
                var source = Load(dir);
                if (source.Manifest.Id == Path.GetFileName(dir)) list.Add(source);
            }
            catch (Exception ex) when (ex is ModuleException or IOException or UnauthorizedAccessException)
            {
                // A module folder someone changed by hand: not shown, rather than stopping the others.
            }
        }
        return list;
    }

    /// <summary>Reads a .modalmodule (a zip with module.json and its main script at the top).</summary>
    public static ModuleSource ReadPackage(string path)
    {
        if (!IsPackage(path))
        {
            var ext = Path.GetExtension(path);
            throw new ModuleException(ext.Length > 0 ? $"That's a {ext} file. Modal only adds {Extension} files." : $"Modal only adds {Extension} files.");
        }
        var info = new FileInfo(path);
        if (!info.Exists) throw new ModuleException("That file isn't there any more.");
        if (info.Length > MaxPackageBytes) throw new ModuleException("That file is far bigger than a module could be.");
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var json = ReadEntry(zip, "module.json", MaxManifestBytes)
                ?? throw new ModuleException("There's no module.json inside, so it isn't a module.");
            var manifest = ModuleManifest.Parse(json);
            var code = ReadEntry(zip, manifest.Main, MaxCodeBytes)
                ?? throw new ModuleException($"Its module.json points to {manifest.Main}, which isn't in the file.");
            return new ModuleSource(manifest, code, Signature: ReadEntry(zip, ModuleSignature.FileName, ModuleSignature.MaxBytes))
            {
                ManifestJson = json,
                Files = ReadFiles(manifest, name => zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == name)?.Open()),
            };
        }
        catch (InvalidDataException)
        {
            throw new ModuleException($"{Path.GetFileName(path)} is damaged, or isn't really a module.");
        }
    }

    /// <summary>A module being written: its folder, read as it is now.</summary>
    public static ModuleSource ReadFolder(string folder)
    {
        var json = Path.Combine(folder, "module.json");
        if (!File.Exists(json)) throw new ModuleException("That folder has no module.json at its top.");
        var text = ReadFile(json, MaxManifestBytes);
        var manifest = ModuleManifest.Parse(text);
        var main = Path.Combine(folder, manifest.Main);
        if (!File.Exists(main)) throw new ModuleException($"Its module.json points to {manifest.Main}, which isn't in the folder.");
        var sig = Path.Combine(folder, ModuleSignature.FileName);
        return new ModuleSource(manifest, ReadFile(main, MaxCodeBytes), Path.GetFullPath(folder), File.Exists(sig) ? ReadFile(sig, ModuleSignature.MaxBytes) : null)
        {
            ManifestJson = text,
            Files = ReadFiles(manifest, name => OpenInside(folder, name)),
        };
    }

    /// <summary>Keeps Modal's own copy (replacing an older version of it; its data stays).</summary>
    public ModuleSource Install(ModuleSource source)
    {
        var id = source.Manifest.Id;
        Directory.CreateDirectory(_root);
        var target = Path.Combine(_root, id);
        var temp = Path.Combine(_root, "." + id + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            // The file as it came (what a signature covers), not rewritten from what this Modal read out of it
            File.WriteAllText(Path.Combine(temp, "module.json"), source.ManifestJson ?? ModalJson.Serialize(source.Manifest), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(temp, source.Manifest.Main), source.Code, new UTF8Encoding(false));
            foreach (var (name, bytes) in source.Files)
            {
                var path = Path.Combine(temp, name.Replace('/', Path.DirectorySeparatorChar)); // (a checked name: ModuleManifest.Files)
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            if (source.Signature is not null) File.WriteAllText(Path.Combine(temp, ModuleSignature.FileName), source.Signature, new UTF8Encoding(false));
            // The old copy is moved aside whole (a rename) rather than deleted file by file: if one of its files is
            // held open, it stays as it was and working, never half deleted
            var old = Directory.Exists(target) ? temp + "-old" : null;
            if (old is not null) Directory.Move(target, old);
            try
            {
                Directory.Move(temp, target);
            }
            catch
            {
                if (old is not null) Directory.Move(old, target);
                throw;
            }
            if (old is not null)
            {
                try { Directory.Delete(old, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left over, harmless */ }
            }
        }
        catch
        {
            try { Directory.Delete(temp, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return source with { DevFolder = null };
    }

    /// <summary>Takes the module away, and the data it kept.</summary>
    public void Remove(string id)
    {
        var dir = Path.Combine(_root, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        DeleteData(id);
    }

    public void DeleteData(string id)
    {
        foreach (var data in new[] { DataFile(id), SecretsFile(id) })
            if (File.Exists(data)) File.Delete(data);
    }

    public string DataFile(string id) => Path.Combine(_data, id + ".json");

    /// <summary>What it keeps with <c>modal.secrets</c>, encrypted (<see cref="ModuleSecrets"/>). (No id ends in "!".)</summary>
    public string SecretsFile(string id) => Path.Combine(_data, id + "!secrets.json");

    private static ModuleSource Load(string dir)
    {
        var json = ReadFile(Path.Combine(dir, "module.json"), MaxManifestBytes);
        var manifest = ModuleManifest.Parse(json);
        var sig = Path.Combine(dir, ModuleSignature.FileName);
        return new ModuleSource(manifest, ReadFile(Path.Combine(dir, manifest.Main), MaxCodeBytes),
            Signature: File.Exists(sig) ? ReadFile(sig, ModuleSignature.MaxBytes) : null)
        {
            ManifestJson = json,
            Files = ReadFiles(manifest, name => OpenInside(dir, name)),
        };
    }

    /// <summary>The files its module.json names, each and all together no bigger than a module's could be.</summary>
    public static IReadOnlyList<KeyValuePair<string, byte[]>> ReadFiles(ModuleManifest manifest, Func<string, Stream?> open)
    {
        var files = new List<KeyValuePair<string, byte[]>>();
        var total = 0;
        foreach (var name in manifest.Files)
        {
            using var stream = open(name) ?? throw new ModuleException($"Its module.json lists {name}, which isn't there.");
            var bytes = ReadBytes(stream, name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? MaxCodeBytes : MaxFileBytes, name);
            if ((total += bytes.Length) > MaxFilesBytes) throw new ModuleException($"Its files are bigger than {MaxFilesBytes / 1024 / 1024} MB together.");
            files.Add(new(name, bytes));
        }
        // An icon of its own is read now, so what's wrong with it is said here (one made for a newer Modal may say more)
        if (manifest.IsSupported && ModuleIcon.IsFile(manifest.Sidebar?.Icon)) ModuleIcon.Read(manifest.Sidebar!.Icon!, files);
        return files;
    }

    /// <summary>A file of a module's folder: a plain one in it, never through a link to somewhere else.</summary>
    private static Stream? OpenInside(string folder, string name)
    {
        var path = Path.GetFullPath(folder);
        foreach (var part in name.Split('/'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget is not null) throw new ModuleException($"{name} is behind a link, so it isn't read.");
        }
        return File.Exists(path) ? File.OpenRead(path) : null;
    }

    private static string? ReadEntry(ZipArchive zip, string name, int max)
    {
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == name);
        if (entry is null) return null;
        // The size a zip claims can be a lie: read no more than the limit, whatever it says.
        using var stream = entry.Open();
        return ReadLimited(stream, max, name);
    }

    private static string ReadFile(string path, int max)
    {
        using var stream = File.OpenRead(path);
        return ReadLimited(stream, max, Path.GetFileName(path));
    }

    private static byte[] ReadBytes(Stream stream, int max, string name)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > max) throw new ModuleException($"Its {name} is bigger than {max / 1024} KB.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static string ReadLimited(Stream stream, int max, string name) =>
        new UTF8Encoding(false).GetString(ReadBytes(stream, max, name)).TrimStart('\uFEFF');
}

/// <summary>
/// Keys and tokens a module keeps (<c>modal.secrets</c>): a few short texts, encrypted before they reach the disk the way
/// Modal's own sign-ins are. No other module can read them, and they go when the module does.
/// </summary>
public sealed class ModuleSecrets
{
    public const int MaxValues = 32;
    public const int MaxLength = 8 * 1024;

    private readonly string _file;
    private readonly Dictionary<string, string> _values;
    private readonly object _lock = new();

    private readonly int _most;

    public ModuleSecrets(string file, int most = MaxValues)
    {
        (_file, _most) = (file, most);
        try
        {
            _values = ModalJson.ReadKept<Dictionary<string, string>>(file) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _values = new();
        }
    }

    public string? Get(string key)
    {
        lock (_lock) return _values.TryGetValue(key, out var kept) ? Security.SecretProtector.Unprotect(kept) : null;
    }

    public void Set(string key, string? value)
    {
        if (string.IsNullOrEmpty(key) || key.Length > ModuleStorage.MaxKeyLength) throw new ModuleException($"A secret's name is 1 to {ModuleStorage.MaxKeyLength} characters.");
        if (value?.Length > MaxLength) throw new ModuleException($"A secret is at most {MaxLength / 1024} KB.");
        lock (_lock)
        {
            if (value is null) _values.Remove(key);
            else if (_values.Count >= _most && !_values.ContainsKey(key)) throw new ModuleException($"A module keeps at most {_most} of these.");
            else _values[key] = Security.SecretProtector.Protect(value);
            ModalJson.WritePrivateFile(_file, _values);
        }
    }
}

/// <summary>
/// The data a module keeps (<c>modal.storage</c>): JSON values by key, 4 MB in all, in a file of its own.
/// </summary>
public sealed class ModuleStorage
{
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>Room for an instance's id in it: those are made from its name, however long that is.</summary>
    public const int MaxKeyLength = 256;

    private readonly string _file;
    private readonly Dictionary<string, string> _values;
    private readonly object _lock = new();

    public ModuleStorage(string file)
    {
        _file = file;
        try
        {
            // A damaged file is copied aside before the module's next save goes over it
            _values = ModalJson.ReadKept<Dictionary<string, string>>(file) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _values = new();
        }
    }

    /// <summary>How much of the 4 MB is used.</summary>
    public int UsedBytes
    {
        get { lock (_lock) return Size(_values); }
    }

    /// <summary>The value's JSON, or null.</summary>
    public string? Get(string key)
    {
        lock (_lock) return _values.TryGetValue(key, out var json) ? json : null;
    }

    /// <summary>Keeps a value (as JSON; null removes it). Over the 4 MB, nothing changes and the module is told.</summary>
    public void Set(string key, string? json)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength) throw new ModuleException($"Storage keys are 1 to {MaxKeyLength} characters.");
        lock (_lock)
        {
            var next = new Dictionary<string, string>(_values);
            if (json is null) next.Remove(key);
            else next[key] = json;
            if (Size(next) > MaxBytes) throw new ModuleException("That's more than the 4 MB a module can keep.");
            _values.Clear();
            foreach (var pair in next) _values[pair.Key] = pair.Value;
            ModalJson.WriteFile(_file, _values);
        }
    }

    private static int Size(Dictionary<string, string> values) =>
        values.Sum(p => Encoding.UTF8.GetByteCount(p.Key) + Encoding.UTF8.GetByteCount(p.Value));
}
