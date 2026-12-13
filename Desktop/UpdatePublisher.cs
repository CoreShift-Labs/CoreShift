using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreShift.Desktop;

internal static class UpdatePublisher
{
    private const uint Verify = 1, Close = 2;
    private static readonly Guid Authenticode = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
    private static readonly byte[]? ExpectedCertificate = ReadPin();

    internal static bool IsConfigured => ExpectedCertificate is not null;

    private static byte[]? ReadPin()
    {
        string? value = typeof(UpdatePublisher).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(item => item.Key == "UpdatePublisherSha256")?.Value;
        return value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            ? Convert.FromHexString(value) : null;
    }

    internal static void VerifyInstaller(FileStream installer)
    {
        if (ExpectedCertificate is null)
            throw new InvalidDataException("No CoreShift update publisher is configured.");

        installer.Position = 0;
        var file = new FileInfoData
        {
            Size = (uint)Marshal.SizeOf<FileInfoData>(),
            Path = Marshal.StringToCoTaskMemUni(installer.Name),
            Handle = installer.SafeFileHandle.DangerousGetHandle()
        };
        var filePointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<FileInfoData>());
        Marshal.StructureToPtr(file, filePointer, false);
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(),
            UiChoice = 2, // WTD_UI_NONE
            UnionChoice = 1, // WTD_CHOICE_FILE
            File = filePointer,
            StateAction = Verify,
            Flags = 0x80 // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
        };
        var action = Authenticode;
        try
        {
            int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (status != 0)
                throw new InvalidDataException($"Windows rejected the installer signature (0x{status:X8}).");

            var provider = WTHelperProvDataFromStateData(data.State);
            var signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            var certificate = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
            if (certificate == IntPtr.Zero)
                throw new InvalidDataException("The verified installer has no publisher certificate.");

            var context = Marshal.PtrToStructure<ProviderCertificate>(certificate).Context;
            if (context == IntPtr.Zero)
                throw new InvalidDataException("The verified installer has no publisher certificate.");

            var encoded = Marshal.PtrToStructure<CertificateContext>(context);
            byte[] der = new byte[encoded.Length];
            Marshal.Copy(encoded.Encoded, der, 0, der.Length);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(der), ExpectedCertificate))
                throw new InvalidDataException("The installer certificate does not match the configured CoreShift publisher.");
        }
        finally
        {
            if (data.State != IntPtr.Zero)
            {
                data.StateAction = Close;
                _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            Marshal.FreeCoTaskMem(filePointer);
            Marshal.FreeCoTaskMem(file.Path);
            GC.KeepAlive(installer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoData
    {
        internal uint Size;
        internal IntPtr Path, Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal IntPtr CallbackData, SipData;
        internal uint UiChoice, RevocationChecks, UnionChoice;
        internal IntPtr File;
        internal uint StateAction;
        internal IntPtr State, Url;
        internal uint Flags, UiContext;
        internal IntPtr SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificate
    {
        internal uint Size;
        internal IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateContext
    {
        internal uint Encoding;
        internal IntPtr Encoded;
        internal int Length;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr owner, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint index,
        [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
}
