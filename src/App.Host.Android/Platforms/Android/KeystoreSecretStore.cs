using Android.Content;
using Android.Security.Keystore;
using App.Core;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace App.Host.Mobile;

/// <summary>Passwörter liegen verschlüsselt in den App-Daten, der Schlüssel dazu verlässt den Android-Keystore nie.</summary>
public sealed class KeystoreSecretStore : ISecretStore
{
    private const string Provider = "AndroidKeyStore", Alias = "beisl-secrets", Algorithm = "AES/GCM/NoPadding";
    private const int NonceLength = 12, TagBits = 128;

    private static ISharedPreferences Preferences =>
        global::Android.App.Application.Context.GetSharedPreferences("secrets", FileCreationMode.Private)!;

    public string? Get(string key)
    {
        if (Preferences.GetString(key, null) is not { } stored) return null;
        return Guard(() =>
        {
            var data = Convert.FromBase64String(stored);
            var cipher = Cipher.GetInstance(Algorithm)!;
            cipher.Init(CipherMode.DecryptMode, GetKey(), new GCMParameterSpec(TagBits, data, 0, NonceLength));
            return System.Text.Encoding.UTF8.GetString(cipher.DoFinal(data, NonceLength, data.Length - NonceLength)!);
        });
    }

    public void Set(string key, string? secret)
    {
        using var editor = Preferences.Edit()!;
        if (secret is null) editor.Remove(key);
        else
        {
            editor.PutString(key, Guard(() =>
            {
                var cipher = Cipher.GetInstance(Algorithm)!;
                cipher.Init(CipherMode.EncryptMode, GetKey());
                return Convert.ToBase64String([.. cipher.GetIV()!, .. cipher.DoFinal(System.Text.Encoding.UTF8.GetBytes(secret))!]);
            }));
        }
        if (!editor.Commit()) throw new SecretStoreException("Das Passwort ließ sich nicht speichern.");
    }

    private static IKey GetKey()
    {
        var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (store.GetKey(Alias, null) is { } known) return known;
        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)!;
        generator.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)!.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!.SetKeySize(256)!.Build());
        return generator.GenerateKey()!;
    }

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is GeneralSecurityException or Java.Lang.RuntimeException or FormatException or ArgumentException)
        {
            throw new SecretStoreException("Der Passwortspeicher von Android ist nicht erreichbar: " + e.Message, e);
        }
    }
}
