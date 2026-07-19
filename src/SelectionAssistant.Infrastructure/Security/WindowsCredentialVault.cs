using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Native;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(
    "SelectionAssistant.Infrastructure.Tests")]

namespace SelectionAssistant.Infrastructure.Security;

public sealed class WindowsCredentialVault : ICredentialVault
{
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    private readonly string _targetPrefix;

    public WindowsCredentialVault()
    {
        _targetPrefix = "SelectionAssistant/";
    }

    internal WindowsCredentialVault(string credentialNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialNamespace);
        if (!string.Equals(
                credentialNamespace,
                "SelectionAssistant.Tests",
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Only the test credential namespace is supported by this constructor.",
                nameof(credentialNamespace));
        }

        _targetPrefix = $"{credentialNamespace}/";
    }

    public Task WriteAsync(
        string target,
        string secret,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTargetIsInNamespace(target);
        ArgumentNullException.ThrowIfNull(secret);

        var secretBytes = Encoding.Unicode.GetBytes(secret);
        GCHandle pinnedSecret = default;
        try
        {
            var secretPointer = IntPtr.Zero;
            if (secretBytes.Length > 0)
            {
                pinnedSecret = GCHandle.Alloc(secretBytes, GCHandleType.Pinned);
                secretPointer = pinnedSecret.AddrOfPinnedObject();
            }

            var credential = new NativeMethods.CREDENTIALW
            {
                Type = CredentialTypeGeneric,
                TargetName = target,
                CredentialBlobSize = checked((uint)secretBytes.Length),
                CredentialBlob = secretPointer,
                Persist = CredentialPersistLocalMachine,
                UserName = Environment.UserName,
            };

            if (!NativeMethods.CredWriteW(ref credential, 0))
            {
                throw CreateException("write");
            }

            return Task.CompletedTask;
        }
        finally
        {
            if (pinnedSecret.IsAllocated)
            {
                pinnedSecret.Free();
            }

            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public Task<string?> ReadAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTargetIsInNamespace(target);

        if (!NativeMethods.CredReadW(target, CredentialTypeGeneric, 0, out var credentialPointer))
        {
            var errorCode = Marshal.GetLastWin32Error();
            if (errorCode == ErrorNotFound)
            {
                return Task.FromResult<string?>(null);
            }

            throw new CredentialVaultException("read", errorCode);
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeMethods.CREDENTIALW>(credentialPointer);
            var byteCount = checked((int)credential.CredentialBlobSize);
            if (byteCount == 0)
            {
                return Task.FromResult<string?>(string.Empty);
            }

            var secretBytes = new byte[byteCount];
            try
            {
                Marshal.Copy(credential.CredentialBlob, secretBytes, 0, byteCount);
                return Task.FromResult<string?>(Encoding.Unicode.GetString(secretBytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }
        }
        finally
        {
            NativeMethods.CredFree(credentialPointer);
        }
    }

    public Task DeleteAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTargetIsInNamespace(target);
        DeleteCredential(target);
        return Task.CompletedTask;
    }

    public Task DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!NativeMethods.CredEnumerateW(
                $"{_targetPrefix}*",
                0,
                out var count,
                out var credentialsPointer))
        {
            var errorCode = Marshal.GetLastWin32Error();
            if (errorCode == ErrorNotFound)
            {
                return Task.CompletedTask;
            }

            throw new CredentialVaultException("enumerate", errorCode);
        }

        try
        {
            for (var index = 0u; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pointerOffset = checked((int)index * IntPtr.Size);
                var credentialPointer = Marshal.ReadIntPtr(credentialsPointer, pointerOffset);
                var credential = Marshal.PtrToStructure<NativeMethods.CREDENTIALW>(credentialPointer);
                if (credential.TargetName is not null
                    && credential.TargetName.StartsWith(_targetPrefix, StringComparison.Ordinal))
                {
                    DeleteCredential(credential.TargetName);
                }
            }

            return Task.CompletedTask;
        }
        finally
        {
            NativeMethods.CredFree(credentialsPointer);
        }
    }

    private static CredentialVaultException CreateException(string operation) =>
        new(operation, Marshal.GetLastWin32Error());

    private static void DeleteCredential(string target)
    {
        if (NativeMethods.CredDeleteW(target, CredentialTypeGeneric, 0))
        {
            return;
        }

        var errorCode = Marshal.GetLastWin32Error();
        if (errorCode != ErrorNotFound)
        {
            throw new CredentialVaultException("delete", errorCode);
        }
    }

    private void EnsureTargetIsInNamespace(string target)
    {
        if (string.IsNullOrEmpty(target)
            || !target.StartsWith(_targetPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Credential target is outside the configured namespace.",
                nameof(target));
        }
    }
}

public sealed class CredentialVaultException(string operation, int nativeErrorCode)
    : Exception($"Credential vault {operation} failed with Win32 error {nativeErrorCode}.")
{
    public string Operation { get; } = operation;

    public int NativeErrorCode { get; } = nativeErrorCode;
}
