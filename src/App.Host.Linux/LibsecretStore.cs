using System.Runtime.InteropServices;
using App.Core;

namespace App.Host.Linux;

/// <summary>Passwörter im Schlüsselbund des Systems (GNOME Keyring, KWallet, KeePassXC …) über libsecret.</summary>
/// <param name="profile">Trennt mehrere Datenordner voneinander.</param>
public sealed partial class LibsecretStore(string profile) : ISecretStore
{
    private const string Secret = "libsecret-1.so.0", GLib = "libglib-2.0.so.0";
    // SecretSchema: Name, Flags, 32 Attribute aus Name und Typ, reservierter Platz
    private static readonly int SchemaSize = IntPtr.Size * (2 + 32 * 2 + 8);
    private static readonly Lazy<IntPtr> Schema = new(CreateSchema);
    private static readonly Lazy<(IntPtr Hash, IntPtr Equal)> StringKeys = new(() =>
    {
        var glib = NativeLibrary.Load(GLib);
        return (NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
    });

    public string? Get(string key) => WithAttributes(key, attributes =>
    {
        var pointer = LookupSync(Schema.Value, attributes, 0, out var error);
        Check(error);
        if (pointer == 0) return null;
        try { return Marshal.PtrToStringUTF8(pointer); }
        finally { PasswordFree(pointer); }
    });

    public void Set(string key, string? secret) => WithAttributes(key, attributes =>
    {
        IntPtr error;
        if (secret is null) ClearSync(Schema.Value, attributes, 0, out error);
        else StoreSync(Schema.Value, attributes, null, "Beisl", secret, 0, out error);
        Check(error);
        return true;
    });

    private T WithAttributes<T>(string key, Func<IntPtr, T> action)
    {
        IntPtr table = 0;
        var strings = new List<IntPtr>();
        IntPtr Text(string text)
        {
            strings.Add(Marshal.StringToCoTaskMemUTF8(text));
            return strings[^1];
        }
        try
        {
            table = HashTableNew(StringKeys.Value.Hash, StringKeys.Value.Equal);
            HashTableInsert(table, Text("profile"), Text(profile));
            HashTableInsert(table, Text("key"), Text(key));
            return action(table);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new SecretStoreException("Für Passwörter wird das Paket libsecret gebraucht.", e);
        }
        finally
        {
            if (table != 0) HashTableUnref(table);
            strings.ForEach(Marshal.FreeCoTaskMem);
        }
    }

    private static void Check(IntPtr error)
    {
        if (error == 0) return;
        var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)); // nach domain und code
        ErrorFree(error);
        throw new SecretStoreException("Der Schlüsselbund ist nicht erreichbar: " + message);
    }

    private static IntPtr CreateSchema()
    {
        var schema = Marshal.AllocHGlobal(SchemaSize); // lebt so lange wie das Programm
        Marshal.Copy(new byte[SchemaSize], 0, schema, SchemaSize);
        Marshal.WriteIntPtr(schema, Marshal.StringToCoTaskMemUTF8("Beisl.Password"));
        foreach (var (name, index) in new[] { "profile", "key" }.Select((n, i) => (n, i)))
            Marshal.WriteIntPtr(schema, IntPtr.Size * (2 + index * 2), Marshal.StringToCoTaskMemUTF8(name)); // Typ 0 = Text
        return schema;
    }

    [LibraryImport(Secret, EntryPoint = "secret_password_lookupv_sync")]
    private static partial IntPtr LookupSync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);
    [LibraryImport(Secret, EntryPoint = "secret_password_storev_sync", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StoreSync(IntPtr schema, IntPtr attributes, string? collection, string label, string password, IntPtr cancellable, out IntPtr error);
    [LibraryImport(Secret, EntryPoint = "secret_password_clearv_sync")]
    private static partial int ClearSync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);
    [LibraryImport(Secret, EntryPoint = "secret_password_free")]
    private static partial void PasswordFree(IntPtr password);
    [LibraryImport(GLib, EntryPoint = "g_hash_table_new")]
    private static partial IntPtr HashTableNew(IntPtr hash, IntPtr equal);
    [LibraryImport(GLib, EntryPoint = "g_hash_table_insert")]
    private static partial int HashTableInsert(IntPtr table, IntPtr key, IntPtr value);
    [LibraryImport(GLib, EntryPoint = "g_hash_table_unref")]
    private static partial void HashTableUnref(IntPtr table);
    [LibraryImport(GLib, EntryPoint = "g_error_free")]
    private static partial void ErrorFree(IntPtr error);
}
