using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Security.Cryptography;

namespace KeyboardTyper;

internal sealed class MacroLibrary
{
    private readonly string directory;
    private readonly DataContractJsonSerializer serializer = new(typeof(MacroWorkspace));
    private bool readFailed;

    internal MacroLibrary(string? directory = null) => this.directory = directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyboardTyper");

    internal MacroWorkspace Load()
    {
        try
        {
            string path = Path.Combine(directory, "macros.v2");
            string legacyPath = Path.Combine(directory, "macros.v1");
            MacroWorkspace workspace;
            if (File.Exists(path))
            {
                workspace = Read<MacroWorkspace>(path, serializer);
            }
            else
            {
                var legacy = File.Exists(legacyPath)
                    ? Read<List<MacroRecipe>>(legacyPath, new DataContractJsonSerializer(typeof(List<MacroRecipe>))) : null;
                workspace = MacroWorkspace.Create(legacy);
            }

            return workspace.IsValid() ? workspace : throw new SerializationException();
        }
        catch (Exception error) when (IsStorageError(error))
        {
            readFailed = true;
            return MacroWorkspace.Create();
        }
    }

    internal bool ReadFailed => readFailed;

    internal static T Read<T>(string path, DataContractJsonSerializer format) where T : class
    {
        byte[] payload = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            using var stream = new MemoryStream(payload);
            return format.ReadObject(stream) as T ?? throw new SerializationException();
        }
        finally
        {
            Array.Clear(payload, 0, payload.Length);
        }
    }

    internal bool TrySave(MacroWorkspace workspace)
    {
        if (readFailed || !workspace.IsValid())
            return false;

        return Write(Path.Combine(directory, "macros.v2"), serializer, workspace);
    }

    internal static bool Write(string path, DataContractJsonSerializer format, object value)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var stream = new MemoryStream();
            format.WriteObject(stream, value);
            byte[] payload = stream.ToArray();
            try
            {
                byte[] protectedPayload = ProtectedData.Protect(payload, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporary, protectedPayload);
            }
            finally
            {
                Array.Clear(payload, 0, payload.Length);
                Array.Clear(stream.GetBuffer(), 0, (int)stream.Length);
            }

            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (IsStorageError(error)) { }
        }
    }

    internal static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException
        or SerializationException or CryptographicException or SecurityException;
}
