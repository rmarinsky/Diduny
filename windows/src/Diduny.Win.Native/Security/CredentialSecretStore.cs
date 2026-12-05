using System.Runtime.InteropServices;
using System.Text;
using Diduny.Win.Core.Session;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Credentials;

namespace Diduny.Win.Native.Security;

/// <summary>
/// Spec 08 section 10: Credential Manager, CRED_TYPE_GENERIC, CRED_PERSIST_LOCAL_MACHINE, one credential per key,
/// target "Diduny/&lt;channel&gt;/&lt;key&gt;". A blob is at most 2560 bytes; larger values fail (sizes not measured yet).
/// </summary>
public sealed unsafe class CredentialSecretStore(string channel) : ISecretStore
{
    public const int MaxBlobBytes = 2560;
    private const int ErrorNotFound = 1168;

    public string Target(string key) => $"Diduny/{channel}/{key}";

    public string? Read(string key)
    {
        CREDENTIALW* credential;
        fixed (char* target = Target(key))
        {
            if (!PInvoke.CredRead(target, CRED_TYPE.CRED_TYPE_GENERIC, 0, &credential))
            {
                return null;
            }
        }

        try
        {
            return Encoding.UTF8.GetString(credential->CredentialBlob, (int)credential->CredentialBlobSize);
        }
        finally
        {
            PInvoke.CredFree(credential);
        }
    }

    public void Write(string key, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > MaxBlobBytes)
        {
            throw new ArgumentException("The value is larger than a credential blob.", nameof(value));
        }

        fixed (byte* blob = bytes)
        fixed (char* target = Target(key))
        fixed (char* user = "Diduny")
        {
            var credential = new CREDENTIALW
            {
                Type = CRED_TYPE.CRED_TYPE_GENERIC,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
                UserName = user,
            };
            if (!PInvoke.CredWrite(&credential, 0))
            {
                throw new InvalidOperationException($"CredWrite failed ({Marshal.GetLastPInvokeError()})");
            }
        }
    }

    public void Delete(string key)
    {
        if (!PInvoke.CredDelete(Target(key), CRED_TYPE.CRED_TYPE_GENERIC) && Marshal.GetLastPInvokeError() != ErrorNotFound)
        {
            throw new InvalidOperationException($"CredDelete failed ({Marshal.GetLastPInvokeError()})");
        }
    }
}
