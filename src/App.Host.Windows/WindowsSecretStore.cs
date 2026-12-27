using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using App.Core;

namespace App.Host.Windows;

/// <summary>Passwörter in der Windows-Anmeldeinformationsverwaltung.</summary>
public sealed class WindowsSecretStore(string prefix) : ISecretStore
{
    private const int Generic = 1, LocalMachine = 2, NotFound = 1168;

    private static SecretStoreException Failed()
    {
        var error = new Win32Exception();
        return new("Die Windows-Anmeldeinformationsverwaltung meldet: " + error.Message, error);
    }

    public string? Get(string key)
    {
        if (!CredRead(prefix + key, Generic, 0, out var pointer)) return Marshal.GetLastWin32Error() == NotFound ? null : throw Failed();
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Set(string key, string? secret)
    {
        if (secret is null)
        {
            if (!CredDelete(prefix + key, Generic, 0) && Marshal.GetLastWin32Error() != NotFound) throw Failed();
            return;
        }
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = Generic, TargetName = prefix + key, BlobSize = bytes.Length, Blob = blob, Persist = LocalMachine, UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0)) throw Failed();
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr buffer);
}
