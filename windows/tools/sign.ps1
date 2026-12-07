# Signs one file with the OV code-signing certificate on the cloud HSM (DECISIONS 3).
# Velopack calls this once for each unsigned exe and dll and for the installer:
#   vpk pack ... --signTemplate "pwsh -NoProfile -File windows/tools/sign.ps1 {{file}}"
#
# Signer: SSL.com eSigner CodeSignTool. It signs with SHA-256 and adds an RFC 3161 timestamp from ts.ssl.com.
# OPEN-QUESTION (Roman): the certificate vendor. If it is Certum SimplySign instead, only this script changes
# (signtool /fd sha256 /tr http://time.certum.pl /td sha256 with the SimplySign key) and the secret names in
# docs/release.md.
#
# Secrets come from the environment only (the workflow maps them from GitHub secrets):
#   WINDOWS_SIGN_USERNAME, WINDOWS_SIGN_PASSWORD, WINDOWS_SIGN_CREDENTIAL_ID, WINDOWS_SIGN_TOTP_SECRET
#   CODESIGNTOOL_DIR: the folder of the unpacked CodeSignTool (set by the workflow).
param([Parameter(Mandatory = $true)][string]$File)

$ErrorActionPreference = 'Stop'

foreach ($name in 'WINDOWS_SIGN_USERNAME', 'WINDOWS_SIGN_PASSWORD', 'WINDOWS_SIGN_CREDENTIAL_ID', 'WINDOWS_SIGN_TOTP_SECRET', 'CODESIGNTOOL_DIR') {
    if (-not [Environment]::GetEnvironmentVariable($name)) { throw "sign.ps1: $name is not set" }
}

$tool = Join-Path $env:CODESIGNTOOL_DIR 'CodeSignTool.bat'
Push-Location $env:CODESIGNTOOL_DIR   # CodeSignTool reads its conf/ folder from the working directory.
try {
    # -override=true signs the file in place.
    $output = & $tool sign `
        "-username=$env:WINDOWS_SIGN_USERNAME" `
        "-password=$env:WINDOWS_SIGN_PASSWORD" `
        "-credential_id=$env:WINDOWS_SIGN_CREDENTIAL_ID" `
        "-totp_secret=$env:WINDOWS_SIGN_TOTP_SECRET" `
        "-input_file_path=$File" `
        '-override=true' 2>&1
    $code = $LASTEXITCODE
}
finally {
    Pop-Location
}

# CodeSignTool can exit 0 on an error, so also check its output and the signature itself.
if ($code -ne 0 -or ($output -match 'Error')) {
    $output | Write-Host
    throw "sign.ps1: CodeSignTool failed for $(Split-Path $File -Leaf)"
}
$sig = Get-AuthenticodeSignature -LiteralPath $File
if ($sig.Status -ne 'Valid' -or -not $sig.TimeStamperCertificate) {
    throw "sign.ps1: $(Split-Path $File -Leaf) has no valid timestamped signature (status $($sig.Status))"
}
Write-Host "signed $(Split-Path $File -Leaf)"
