using Microsoft.Win32.SafeHandles;
using SelectionAssistant.Infrastructure.Native;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SelectionAssistant.Infrastructure.Windows;

internal enum ProcessIntegrityComparison
{
    NotHigher,
    Higher,
    Unknown
}

internal interface IProcessInspector
{
    string? GetProcessName(uint processId);
    ProcessIntegrityComparison CompareIntegrity(uint processId);
}

internal sealed class ProcessInspector : IProcessInspector
{
    public string? GetProcessName(uint processId)
    {
        try
        {
            if (processId == 0)
            {
                return null;
            }

            using var process = Process.GetProcessById(checked((int)processId));
            return process.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public ProcessIntegrityComparison CompareIntegrity(uint processId)
    {
        try
        {
            if (processId == 0)
            {
                return ProcessIntegrityComparison.Unknown;
            }

            using var targetProcess = NativeMethods.OpenProcess(
                NativeMethods.ProcessQueryLimitedInformation,
                false,
                processId);
            if (targetProcess.IsInvalid)
            {
                return ProcessIntegrityComparison.Unknown;
            }

            using var currentProcess = Process.GetCurrentProcess();
            var currentIntegrity = GetIntegrityLevel(currentProcess.SafeHandle);
            var targetIntegrity = GetIntegrityLevel(targetProcess);
            if (currentIntegrity is null || targetIntegrity is null)
            {
                return ProcessIntegrityComparison.Unknown;
            }

            return targetIntegrity > currentIntegrity
                ? ProcessIntegrityComparison.Higher
                : ProcessIntegrityComparison.NotHigher;
        }
        catch (Exception)
        {
            return ProcessIntegrityComparison.Unknown;
        }
    }

    private static int? GetIntegrityLevel(SafeProcessHandle process)
    {
        var opened = NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out var token);
        using (token)
        {
            if (!opened || token.IsInvalid)
            {
                return null;
            }

            _ = NativeMethods.GetTokenInformation(
                token,
                NativeMethods.TokenIntegrityLevel,
                0,
                0,
                out var requiredLength);
            if (requiredLength == 0)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal(checked((int)requiredLength));
            try
            {
                if (!NativeMethods.GetTokenInformation(
                        token,
                        NativeMethods.TokenIntegrityLevel,
                        buffer,
                        requiredLength,
                        out _))
                {
                    return null;
                }

                var label = Marshal.PtrToStructure<TokenMandatoryLabel>(buffer);
                if (label.Label.Sid == 0)
                {
                    return null;
                }

                var countPointer = NativeMethods.GetSidSubAuthorityCount(label.Label.Sid);
                if (countPointer == 0)
                {
                    return null;
                }

                var count = Marshal.ReadByte(countPointer);
                if (count == 0)
                {
                    return null;
                }

                var integrityPointer = NativeMethods.GetSidSubAuthority(label.Label.Sid, (uint)(count - 1));
                return integrityPointer == 0 ? null : Marshal.ReadInt32(integrityPointer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SidAndAttributes
    {
        internal readonly nint Sid;
        internal readonly uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct TokenMandatoryLabel
    {
        internal readonly SidAndAttributes Label;
    }
}
