using System.Runtime.InteropServices;
using System.Text;

namespace RonPresence;

/// <summary>
/// Accès à la réflexion d'Unreal Engine 5. Tout est retrouvé par nom ou par structure au démarrage,
/// sans adresse codée en dur : une mise à jour du jeu ne casse donc pas la lecture en temps normal.
/// Les propriétés se désignent par « Classe.Propriété » ; objet nul ou propriété disparue donnent une valeur vide.
/// </summary>
internal sealed class UnrealRuntime
{
    private const int ObjectClass = 0x10, ObjectName = 0x18, ObjectOuter = 0x20, ObjectHeaderSize = 0x28;
    private const int ObjectItemSize = 0x18, ObjectsPerChunk = 0x10000;
    private const int FieldClass = 0x08;

    private readonly GameMemory _memory;
    private readonly Dictionary<uint, string> _names = [];
    private readonly Dictionary<string, nint> _classes = [];
    private readonly Dictionary<string, nint> _structs = [];
    private readonly Dictionary<string, nint> _enums = [];
    private readonly Dictionary<string, nint> _singletons = [];
    private readonly Dictionary<string, Property> _properties = [];
    private readonly nint _nameBlocks;
    private readonly nint _objectArray;

    private readonly int _superOffset, _propertiesOffset, _fieldName, _fieldNext, _propertyOffset, _propertyElementSize, _propertySize;

    /// <param name="memory">Mémoire du jeu.</param>
    /// <param name="singletons">Classes dont le jeu ne garde qu'un exemplaire, à retrouver avec <see cref="Singleton"/>.</param>
    public UnrealRuntime(GameMemory memory, params string[] singletons)
    {
        _memory = memory;
        var (address, size) = memory.Section(".data");
        var data = memory.ReadBlock(address, size);

        _nameBlocks = FindNameBlocks(address, data);
        _objectArray = FindObjectArray(address, data);
        IndexObjects(singletons);

        _superOffset = FindSuperOffset();
        (_propertiesOffset, _fieldName, _fieldNext, _propertyOffset, _propertyElementSize) = FindPropertyLayout();
        _propertySize = FindPropertySize();
    }

    // ---- Localisation des tables du moteur ----

    /// <summary>La table des noms commence toujours par « None ».</summary>
    private nint FindNameBlocks(nint address, byte[] data)
    {
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        Span<byte> entry = stackalloc byte[6];
        for (var i = 1; i < words.Length; i++)
        {
            var block = (nint)words[i];
            if ((block & 0xFFFF) != 0 || !GameMemory.IsPointer(block)) continue;
            if ((uint)words[i - 1] >= 8192 || words[i - 1] >> 32 > 0x20000) continue;
            if (_memory.TryRead(block, entry) && entry[2..].SequenceEqual("None"u8)) return address + i * 8;
        }
        throw new InvalidOperationException("Table des noms Unreal introuvable.");
    }

    private nint FindObjectArray(nint address, byte[] data)
    {
        for (var offset = 0; offset + 0x20 <= data.Length; offset += 8)
        {
            var chunks = (nint)BitConverter.ToInt64(data, offset);
            var maxObjects = BitConverter.ToInt32(data, offset + 0x10);
            var objects = BitConverter.ToInt32(data, offset + 0x14);
            var maxChunks = BitConverter.ToInt32(data, offset + 0x18);
            var usedChunks = BitConverter.ToInt32(data, offset + 0x1C);

            if (!GameMemory.IsPointer(chunks) || objects <= 5000 || objects > maxObjects || maxObjects > 0x4000000) continue;
            if (usedChunks != (objects + ObjectsPerChunk - 1) / ObjectsPerChunk || usedChunks > maxChunks) continue;
            if (Math.Abs(maxChunks - maxObjects / ObjectsPerChunk) > 1) continue;
            if (_memory.Pointer(_memory.Pointer(chunks)) != 0) return address + offset;
        }
        throw new InvalidOperationException("Table des objets Unreal introuvable.");
    }

    /// <summary>Recense classes, structures, énumérations et objets uniques en un seul parcours.</summary>
    private void IndexObjects(string[] singletons)
    {
        var headers = Objects();
        var metaClass = headers.First(o => o.Class == o.Address && NameOf(o.Address) == "Class").Address;
        foreach (var o in headers)
            if (o.Class == metaClass) _classes.TryAdd(NameOf(o.Address), o.Address);

        nint structs = Class("ScriptStruct"), enums = Class("Enum");
        foreach (var o in headers)
        {
            if (o.Class == structs) _structs.TryAdd(NameOf(o.Address), o.Address);
            else if (o.Class == enums) _enums.TryAdd(NameOf(o.Address), o.Address);
        }

        foreach (var name in singletons)
        {
            var type = FindClass(name);
            if (type != 0) _singletons[name] = headers.FirstOrDefault(o => o.Class == type && !NameOf(o.Address).StartsWith("Default__", StringComparison.Ordinal)).Address;
        }
    }

    // ---- Détection de la disposition des structures de réflexion ----

    private int FindSuperOffset()
    {
        nint metaClass = Class("Class"), metaStruct = Class("Struct"), field = Class("Field"), root = Class("Object");
        for (var o = ObjectHeaderSize; o < 0x100; o += 8)
            if (_memory.Pointer(metaClass + o) == metaStruct && _memory.Pointer(metaStruct + o) == field && _memory.Pointer(field + o) == root)
                return o;
        throw new InvalidOperationException("Disposition des classes Unreal non reconnue.");
    }

    /// <summary>« Vector » a trois champs connus (X, Y, Z en 0, 8, 16) : ils révèlent où tout est rangé.</summary>
    private (int Properties, int Name, int Next, int Offset, int ElementSize) FindPropertyLayout()
    {
        var vector = _structs["Vector"];
        for (var properties = ObjectHeaderSize; properties < 0x100; properties += 8)
        {
            var x = _memory.Pointer(vector + properties);
            if (x == 0) continue;
            for (var name = 0x18; name <= 0x30; name += 8)
            {
                if (NameAt(x + name) != "X") continue;
                for (var next = 0x10; next <= 0x28; next += 8)
                {
                    var y = _memory.Pointer(x + next);
                    if (y == 0 || NameAt(y + name) != "Y") continue;
                    var z = _memory.Pointer(y + next);
                    if (z == 0 || NameAt(z + name) != "Z") continue;

                    int elementSize = 0, offset = 0;
                    for (var o = name + 8; o < 0x80 && offset == 0; o += 4)
                    {
                        var (a, b, c) = (_memory.Read<int>(x + o), _memory.Read<int>(y + o), _memory.Read<int>(z + o));
                        if (elementSize == 0 && (a, b, c) == (8, 8, 8)) elementSize = o;
                        else if ((a, b, c) == (0, 8, 16)) offset = o;
                    }
                    if (elementSize != 0 && offset != 0) return (properties, name, next, offset, elementSize);
                }
            }
        }
        throw new InvalidOperationException("Disposition des propriétés Unreal non reconnue.");
    }

    /// <summary>Taille de base d'une propriété : juste après se trouve, pour une structure, son type.</summary>
    private int FindPropertySize()
    {
        var transform = _structs["Transform"];
        for (var property = _memory.Pointer(transform + _propertiesOffset); property != 0; property = _memory.Pointer(property + _fieldNext))
            if (NameAt(property + _fieldName) == "Translation")
                for (var o = _propertyOffset + 4 & ~7; o < 0xA0; o += 8)
                    if (_memory.Pointer(property + o) == _structs["Vector"]) return o;
        throw new InvalidOperationException("Taille des propriétés Unreal non reconnue.");
    }

    // ---- Objets et classes ----

    public readonly record struct ObjectHeader(nint Address, nint Class, nint Outer);

    /// <summary>
    /// Tous les objets vivants du jeu (environ 350 000), dans l'ordre de leur création : à réserver aux changements de carte.
    /// Les objets voisins en mémoire sont lus d'un bloc, ce qui évite un appel système par objet.
    /// </summary>
    public ObjectHeader[] Objects()
    {
        const int page = 0x1000, maxSpan = 1 << 16;
        var addresses = ObjectAddresses();
        var order = new int[addresses.Length];
        for (var i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort((nint[])addresses.Clone(), order);

        var headers = new ObjectHeader[addresses.Length];
        var buffer = new byte[maxSpan];
        for (int first = 0, next; first < order.Length; first = next)
        {
            var start = addresses[order[first]];
            var end = start;
            for (next = first; next < order.Length; next++)
            {
                var address = addresses[order[next]];
                if (address - end > page || address - start + ObjectHeaderSize > maxSpan) break;
                end = address;
            }

            var span = buffer.AsSpan(0, (int)(end - start) + ObjectHeaderSize);
            var whole = _memory.TryRead(start, span);
            for (var i = first; i < next; i++)
            {
                var address = addresses[order[i]];
                var header = span.Slice((int)(address - start), ObjectHeaderSize);
                if (whole || _memory.TryRead(address, header))
                    headers[order[i]] = new ObjectHeader(address, MemoryMarshal.Read<nint>(header[ObjectClass..]), MemoryMarshal.Read<nint>(header[ObjectOuter..]));
            }
        }
        return headers;
    }

    private nint[] ObjectAddresses()
    {
        var chunks = _memory.Pointer(_objectArray);
        var remaining = _memory.Read<int>(_objectArray + 0x14);
        var addresses = new List<nint>(Math.Clamp(remaining, 0, 1 << 22));
        for (var chunk = 0; remaining > 0; chunk++, remaining -= ObjectsPerChunk)
        {
            var count = Math.Min(remaining, ObjectsPerChunk);
            var items = _memory.ReadBlock(_memory.Pointer(chunks + chunk * 8), count * ObjectItemSize);
            for (var i = 0; i < count; i++)
                if (MemoryMarshal.Read<nint>(items.AsSpan(i * ObjectItemSize)) is var address && GameMemory.IsPointer(address)) addresses.Add(address);
        }
        return [.. addresses];
    }

    /// <summary>Adresse d'une classe, ou zéro si cette version du jeu ne l'a pas.</summary>
    public nint FindClass(string name) => _classes.GetValueOrDefault(name);

    private nint Class(string name) =>
        FindClass(name) is not 0 and var address ? address : throw new InvalidOperationException($"Classe {name} absente du jeu.");

    public nint Singleton(string className) => _singletons.GetValueOrDefault(className);

    /// <summary>Vrai si l'objet est une instance de la classe ou d'une classe dérivée.</summary>
    public bool IsA(nint instance, string className)
    {
        if (instance == 0 || !_classes.TryGetValue(className, out var type)) return false;
        var current = _memory.Pointer(instance + ObjectClass);
        for (var depth = 0; current != 0 && depth < 32; depth++)
        {
            if (current == type) return true;
            current = _memory.Pointer(current + _superOffset);
        }
        return false;
    }

    public string NameOf(nint instance) => NameAt(instance + ObjectName);

    // ---- Propriétés ----

    /// <summary>Mask ne sert qu'aux booléens : plusieurs peuvent partager le même octet.</summary>
    private readonly record struct Property(int Offset, byte Mask, int Stride)
    {
        public static readonly Property Missing = new(-1, 0, 0);
    }

    public nint Address(nint instance, string property) =>
        instance != 0 && Find(property) is { Offset: >= 0 } p ? instance + p.Offset : 0;

    public nint Pointer(nint instance, string property) => _memory.Pointer(Address(instance, property));

    public T Value<T>(nint instance, string property) where T : unmanaged => _memory.Read<T>(Address(instance, property));

    public bool Flag(nint instance, string property) => (Value<byte>(instance, property) & Find(property).Mask) != 0;

    public string? Text(nint instance, string property) => TextAt(Address(instance, property));

    /// <summary>Adresse de chaque élément d'un tableau de structures.</summary>
    public nint[] Elements(nint instance, string property)
    {
        var stride = Find(property).Stride;
        var (items, count) = ArrayAt(Address(instance, property));
        var result = new nint[stride > 0 ? count : 0];
        for (var i = 0; i < result.Length; i++) result[i] = items + i * stride;
        return result;
    }

    /// <summary>Objets référencés par un tableau de pointeurs.</summary>
    public nint[] Pointers(nint instance, string property)
    {
        var (items, count) = ArrayAt(Address(instance, property));
        var result = new nint[count];
        return _memory.TryRead(items, MemoryMarshal.AsBytes(result.AsSpan())) ? [.. result.Where(GameMemory.IsPointer)] : [];
    }

    /// <summary>Adresse de la valeur associée à une clé de 8 octets (nom ou étiquette) dans une TMap.</summary>
    public nint MapValue(nint instance, string property, ulong key)
    {
        foreach (var element in Elements(instance, property))
            if (_memory.Read<ulong>(element) == key) return element + sizeof(ulong);
        return 0;
    }

    /// <summary>Valeur numérique d'une constante d'énumération, telle que définie par la version installée du jeu.</summary>
    public byte EnumValue(string type, string name, byte fallback)
    {
        var address = _enums.GetValueOrDefault(type);
        for (var offset = ObjectHeaderSize; address != 0 && offset < 0x60; offset += 8)
        {
            var (items, count) = ArrayAt(address + offset);
            for (var i = 0; i < count; i++)
            {
                var entry = NameAt(items + i * 16);
                if (entry == name || entry.EndsWith("::" + name, StringComparison.Ordinal)) return _memory.Read<byte>(items + i * 16 + 8);
            }
        }
        return fallback;
    }

    private (nint Items, int Count) ArrayAt(nint address)
    {
        const int limit = 1024;
        var items = _memory.Pointer(address);
        var count = _memory.Read<int>(address + 8);
        return items != 0 && count is > 0 and <= limit ? (items, count) : (0, 0);
    }

    private Property Find(string path)
    {
        if (_properties.TryGetValue(path, out var known)) return known;
        var (type, name) = path.Split('.') is [var t, var n] ? (t, n) : throw new ArgumentException(path);
        var found = Search(type, name);
        if (found == Property.Missing) Log.Write($"Propriété absente de cette version du jeu : {path}");
        return _properties[path] = found;
    }

    private Property Search(string type, string name)
    {
        var current = _classes.TryGetValue(type, out var address) ? address : _structs.GetValueOrDefault(type);
        for (var depth = 0; current != 0 && depth < 32; depth++)
        {
            var field = _memory.Pointer(current + _propertiesOffset);
            for (var i = 0; field != 0 && i < 4000; i++)
            {
                if (NameAt(field + _fieldName) == name) return Describe(field);
                field = _memory.Pointer(field + _fieldNext);
            }
            current = _memory.Pointer(current + _superOffset);
        }
        return Property.Missing;
    }

    private Property Describe(nint field)
    {
        var offset = _memory.Read<int>(field + _propertyOffset);
        var details = field + _propertySize;
        switch (NameAt(_memory.Pointer(field + FieldClass)))
        {
            case "BoolProperty":
                var layout = _memory.Read<uint>(details); // taille, octet, masque d'octet, masque de champ
                return new Property(offset + (byte)(layout >> 8), (byte)(layout >> 24), 0);

            case "ArrayProperty":
                var inner = IsProperty(_memory.Pointer(details + 8)) ? _memory.Pointer(details + 8) : _memory.Pointer(details);
                return new Property(offset, 0, _memory.Read<int>(inner + _propertyElementSize));

            case "MapProperty": // chaque élément : clé, valeur, puis 8 octets de chaînage
                var value = _memory.Pointer(details + 8);
                var end = _memory.Read<int>(value + _propertyOffset) + _memory.Read<int>(value + _propertyElementSize);
                return new Property(offset, 0, (end + 7 & ~7) + 8);

            default:
                return new Property(offset, 0, 0);
        }
    }

    private bool IsProperty(nint field) =>
        field != 0 && NameAt(_memory.Pointer(field + FieldClass)).EndsWith("Property", StringComparison.Ordinal);

    // ---- Textes ----

    private string NameAt(nint address)
    {
        var raw = _memory.Read<ulong>(address);
        var (index, number) = ((uint)raw, (uint)(raw >> 32));
        var name = NameEntry(index);
        return number == 0 ? name : $"{name}_{number - 1}";
    }

    private string NameEntry(uint index)
    {
        if (_names.TryGetValue(index, out var known)) return known;
        var block = _memory.Pointer(_nameBlocks + (nint)(index >> 16) * 8);
        if (block == 0) return "";
        var entry = block + (nint)(index & 0xFFFF) * 2;
        var header = _memory.Read<ushort>(entry);
        var wide = (header & 1) != 0;
        var bytes = new byte[(header >> 6) * (wide ? 2 : 1)];
        if (bytes.Length == 0 || !_memory.TryRead(entry + 2, bytes)) return "";
        return _names[index] = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(bytes);
    }

    /// <summary>Lit une FString ; null si l'adresse ne contient pas une chaîne plausible.</summary>
    private string? StringAt(nint address)
    {
        const int maxLength = 512;
        var text = _memory.Pointer(address);
        var (length, capacity) = (_memory.Read<int>(address + 8), _memory.Read<int>(address + 12));
        if (text == 0 || length is <= 1 or > maxLength || capacity < length || capacity > maxLength * 4) return null;
        var bytes = new byte[(length - 1) * 2];
        if (!_memory.TryRead(text, bytes)) return null;
        var value = Encoding.Unicode.GetString(bytes);
        return value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ? null : value;
    }

    /// <summary>
    /// Lit un FText en anglais, quelle que soit la langue du jeu : le texte d'origine y reste à côté de sa traduction.
    /// Un texte composé qui ne se laisse pas recomposer garde la langue du jeu.
    /// </summary>
    private string? TextAt(nint address)
    {
        var data = _memory.Pointer(address);
        if (data == 0) return null;
        var value = StringAt(data + 0x10) is { } composed ? Recompose(data) ?? composed : OriginalText(data);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Texte d'origine, sinon entrée d'une table de chaînes.</summary>
    private string? OriginalText(nint data) =>
        StringAt(data + 0x28) ?? StringAt(_memory.Pointer(_memory.Pointer(data + 0x10) + 0x30) + 0x10);

    /// <summary>Refait en anglais un texte composé d'un modèle et de valeurs, comme « Locate {0} Crystal Meth Labs ».</summary>
    private string? Recompose(nint data)
    {
        const int valueSize = 0x30;
        var text = OriginalText(_memory.Pointer(_memory.Pointer(data + 0x20) + 0x18));
        var (values, count) = ArrayAt(data + 0x30);
        for (var i = 0; text is not null && i < count; i++)
        {
            var value = _memory.Pointer(values + i * valueSize + 0x10);
            if ((StringAt(value + 0x10) ?? OriginalText(value)) is { } word) text = text.Replace($"{{{i}}}", word);
        }
        return text is null || text.Contains('{') ? null : text;
    }
}
