using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace CoreSpec.Native;

public enum FileSignatureStatus { Valid, Unsigned, Invalid, Unverifiable }

public sealed record FileTrustInfo(FileSignatureStatus Status, string? SignerName, bool IsMicrosoftSigned, int WinVerifyTrustStatus)
{
    public string StatusLabel => FileTrustReader.ToStatusLabel(Status);
}

/// <summary>Read-only Authenticode verification (WinVerifyTrust LONG == 0, WTD_UI_NONE, WTD_CACHE_ONLY_URL_RETRIEVAL) and SHLoadIndirectString.</summary>
public static class FileTrustReader
{
    private const uint WTD_UI_NONE = 2u, WTD_CHOICE_FILE = 1u, WTD_STATEACTION_VERIFY = 1u, WTD_STATEACTION_CLOSE = 2u, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000u;
    private const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100), TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
    private const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003), TRUST_E_SUBJECT_NOT_TRUSTED = unchecked((int)0x800B0004);
    private const int TRUST_E_EXPLICIT_DISTRUST = unchecked((int)0x800B0111), TRUST_E_BAD_DIGEST = unchecked((int)0x80096010), CRYPT_E_SECURITY_SETTINGS = unchecked((int)0x80092026);
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly string[] MicrosoftCaPrefixes =
    {
        "CN=Microsoft Root", "CN=Microsoft Identity Verification Root",
        "CN=Microsoft ECC Product Root", "CN=Microsoft Windows Production PCA", "CN=Microsoft Code Signing PCA"
    };

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WINTRUST_FILE_INFO { public uint cbStruct; public char* pcwszFilePath; public IntPtr hFile, pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public WINTRUST_FILE_INFO* pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData, pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);

    public static string ToStatusLabel(FileSignatureStatus status) => status switch
    {
        FileSignatureStatus.Valid => "验证有效",
        FileSignatureStatus.Unsigned => "未检出嵌入签名",
        FileSignatureStatus.Invalid => "签名无效",
        _ => "无法验证"
    };

    public static unsafe FileTrustInfo VerifyEmbeddedSignature(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath) || !File.Exists(filePath))
            return new(FileSignatureStatus.Unverifiable, null, false, unchecked((int)0x80070002));

        Guid action = ActionGenericVerifyV2;
        fixed (char* pPath = filePath)
        {
            var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)sizeof(WINTRUST_FILE_INFO), pcwszFilePath = pPath };
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)sizeof(WINTRUST_DATA), dwUIChoice = WTD_UI_NONE, dwUnionChoice = WTD_CHOICE_FILE,
                pFile = &fileInfo, dwStateAction = WTD_STATEACTION_VERIFY, dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            int status, lastErr;
            try
            {
                status = WinVerifyTrust(INVALID_HANDLE_VALUE, ref action, ref data);
                lastErr = Marshal.GetLastWin32Error();
                if (status == 0)
                {
                    ExtractSignerChain(data.hWVTStateData, out string? signer, out bool isMs);
                    return new(FileSignatureStatus.Valid, signer, isMs, 0);
                }
            }
            catch { return new(FileSignatureStatus.Unverifiable, null, false, -1); }
            finally
            {
                if (data.hWVTStateData != IntPtr.Zero)
                {
                    data.dwStateAction = WTD_STATEACTION_CLOSE;
                    try { WinVerifyTrust(INVALID_HANDLE_VALUE, ref action, ref data); } catch { }
                }
            }
            return new(MapNonZeroStatus(status, lastErr), null, false, status);
        }
    }

    public static FileSignatureStatus MapNonZeroStatus(int status, int lastError = 0) => status switch
    {
        0 => FileSignatureStatus.Valid,
        TRUST_E_NOSIGNATURE => lastError is 0 or TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN
            ? FileSignatureStatus.Unsigned : FileSignatureStatus.Unverifiable,
        TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN => FileSignatureStatus.Unsigned,
        TRUST_E_EXPLICIT_DISTRUST or TRUST_E_SUBJECT_NOT_TRUSTED or TRUST_E_BAD_DIGEST or CRYPT_E_SECURITY_SETTINGS => FileSignatureStatus.Invalid,
        _ when (unchecked((uint)status) & 0xFFFF0000u) is 0x800B0000u or 0x80096000u => FileSignatureStatus.Invalid,
        _ => FileSignatureStatus.Unverifiable
    };

    public static string ResolveIndirectString(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        string trimmed = source.Trim();
        if (!trimmed.StartsWith('@')) return trimmed;
        try
        {
            char[] buf = new char[512];
            if (ShlwapiApi.SHLoadIndirectString(trimmed, buf, (uint)buf.Length, IntPtr.Zero) != 0) return "";
            int nul = Array.IndexOf(buf, '\0');
            string resolved = new string(buf, 0, nul >= 0 ? nul : buf.Length).Trim();
            return resolved.StartsWith('@') ? "" : resolved;
        }
        catch { return ""; }
    }

    private static void ExtractSignerChain(IntPtr stateData, out string? signerName, out bool isMicrosoft)
    {
        signerName = null;
        isMicrosoft = false;
        IntPtr pProvData = stateData != IntPtr.Zero ? WTHelperProvDataFromStateData(stateData) : IntPtr.Zero;
        IntPtr pSgnr = pProvData != IntPtr.Zero ? WTHelperGetProvSignerFromChain(pProvData, 0, false, 0) : IntPtr.Zero;
        if (pSgnr == IntPtr.Zero) return;

        bool hasMsCa = false, isThirdParty = false;
        string? leafSubject = null;
        for (uint idx = 0; idx < 16; idx++)
        {
            IntPtr pProvCert = WTHelperGetProvCertFromChain(pSgnr, idx);
            if (pProvCert == IntPtr.Zero || Marshal.ReadInt32(pProvCert, 0) < 16) break;
            IntPtr pCert = Marshal.ReadIntPtr(pProvCert, 8);
            if (pCert == IntPtr.Zero) continue;
            try
            {
                using var cert = new X509Certificate2(pCert);
                string subj = cert.Subject ?? "";
                if (subj.Contains("Third Party", StringComparison.OrdinalIgnoreCase) ||
                    subj.Contains("Hardware Compatibility Publisher", StringComparison.OrdinalIgnoreCase))
                    isThirdParty = true;
                if (idx == 0)
                {
                    leafSubject = subj;
                    string s = cert.GetNameInfo(X509NameType.SimpleName, false);
                    if (!string.IsNullOrWhiteSpace(s)) signerName = s.Trim();
                }
                else if (!hasMsCa)
                    hasMsCa = Array.Exists(MicrosoftCaPrefixes, p => subj.Contains(p, StringComparison.OrdinalIgnoreCase));
            }
            catch { }
        }
        isMicrosoft = hasMsCa && !isThirdParty && leafSubject != null &&
                      leafSubject.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase);
    }
}
