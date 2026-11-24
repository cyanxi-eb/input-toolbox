using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Security.Cryptography;

namespace KeyboardTyper;

internal sealed class MacroLibrary
{
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeyboardTyper", "macros.v1");
    private readonly DataContractJsonSerializer serializer = new(typeof(List<MacroRecipe>));
    private bool readFailed;

    internal List<MacroRecipe> Load()
    {
        try
        {
            if (!File.Exists(path))
                return [];

            byte[] payload = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try
            {
                using var stream = new MemoryStream(payload);
                var recipes = serializer.ReadObject(stream) as List<MacroRecipe>;
                if (recipes is null || recipes.Exists(recipe => recipe is null || recipe.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(recipe.Name) || recipe.Steps is null ||
                    recipe.Steps.Exists(step => step is null || !step.IsValid())) ||
                    recipes.Select(recipe => recipe.Id).Distinct().Count() != recipes.Count)
                {
                    throw new SerializationException();
                }
                return recipes;
            }
            finally
            {
                Array.Clear(payload, 0, payload.Length);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            readFailed = true;
            return [];
        }
    }

    internal bool ReadFailed => readFailed;

    internal bool TrySave(List<MacroRecipe> recipes)
    {
        if (readFailed)
            return false;

        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var stream = new MemoryStream();
            serializer.WriteObject(stream, recipes);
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

    private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException
        or SerializationException or CryptographicException or SecurityException;
}
