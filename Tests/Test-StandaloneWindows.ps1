# Offline contract test. Load only the handoff functions, with an in-memory HTTP
# response and a process recorder. Never execute or install a downloaded file.
param(
    [string]$Halo3Root = (Join-Path $PSScriptRoot '..\..\halo-3-reloaded'),
    [string]$OdstRoot = (Join-Path $PSScriptRoot '..\..\odst-reloaded')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
Add-Type -ReferencedAssemblies System.Net.Http -TypeDefinition @'
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public sealed class LauncherTestFeed : HttpMessageHandler {
    public string Pointer;
    public byte[] Bundle;
    public int Requests;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) {
        const string url = "https://github.com/madebyjordan/halo-reloaded-launcher/releases/download/halo-reloaded/HaloReloaded-Setup.exe";
        var reply = new HttpResponseMessage(HttpStatusCode.OK);
        reply.RequestMessage = request;
        Requests++;
        if (request.RequestUri.AbsoluteUri == url + ".update") reply.Content = new StringContent(Pointer);
        else if (request.RequestUri.AbsoluteUri == url) reply.Content = new ByteArrayContent(Bundle);
        else throw new InvalidOperationException("Unexpected URL");
        return Task.FromResult(reply);
    }
}
'@

function New-LauncherClient { return [Net.Http.HttpClient]::new($Feed) }
function Send-Report([string]$Line) { $Reports.Add($Line) }
function Start-LauncherHandoff([string]$Path, [string]$Arguments) {
    $Starts.Add((New-LauncherStartInfo $Path $Arguments))
    if ($Case -eq 'bad-package') { throw 'Simulated smoke test failure' }
}

if (-not $PSBoundParameters.ContainsKey('Halo3Root') -and -not (Test-Path -LiteralPath $Halo3Root)) {
    $Halo3Root = Join-Path $PSScriptRoot '..\..\halo-3'
}
$Parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$Fixture = Join-Path $Parent ('Halo & ODST ' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($Fixture)
try {
    $GameData = Join-Path $Fixture 'Data folder'
    $GameProfiles = Join-Path $Fixture 'Profile folder'
    $InstallDir = Join-Path $Fixture 'Standalone (test)'
    $null = [IO.Directory]::CreateDirectory($InstallDir)
    foreach ($Key in 'halo3', 'odst') {
        $Repo = if ($Key -eq 'halo3') { $Halo3Root } else { $OdstRoot }
        $Source = (Resolve-Path -LiteralPath (Join-Path $Repo 'port\packaging\update-windows.ps1')).Path
        $Errors = $Tokens = $null
        $Ast = [Management.Automation.Language.Parser]::ParseFile($Source, [ref]$Tokens, [ref]$Errors)
        if ($Errors) { throw $Errors[0] }
        foreach ($Name in 'Stop-IfCancelled','ConvertFrom-LauncherPointer','Save-LauncherBundle','New-LauncherStartInfo','Install-ReloadedLauncher') {
            $Definition = $Ast.EndBlock.Statements | Where-Object { $_ -is [Management.Automation.Language.FunctionDefinitionAst] -and $_.Name -ceq $Name }
            if (-not $Definition) { throw "Missing $Name" }
            . ([scriptblock]::Create($Definition.Extent.Text))
        }
        $Filename = if ($Key -eq 'halo3') { 'Halo3.exe' } else { 'Halo3ODST.exe' }
        $Entry = Join-Path $InstallDir $Filename
        [IO.File]::WriteAllText($Entry, 'synthetic')
        $Cases = 'accept', 'installed', 'old-install', 'bad-pointer', 'wrong-size', 'too-big', 'bad-hash', 'bad-package', 'cancel', 'old-version'
        foreach ($Case in $Cases) {
            $App = Join-Path $Fixture "$Key $Case"
            $Existing = Join-Path $App 'HaloReloaded.exe'
            $Reports = [Collections.Generic.List[string]]::new()
            $Starts = [Collections.Generic.List[Diagnostics.ProcessStartInfo]]::new()
            $Feed = [LauncherTestFeed]::new()
            $Feed.Bundle = [Text.Encoding]::ASCII.GetBytes('synthetic bundle')
            $Hasher = [Security.Cryptography.SHA256]::Create()
            $Digest = [BitConverter]::ToString($Hasher.ComputeHash($Feed.Bundle)).Replace('-', '').ToLowerInvariant()
            $Hasher.Dispose()
            $Feed.Pointer = "1.1.0 $($Feed.Bundle.Length) $Digest" + [char]10
            if ($Case -in 'installed', 'old-install') {
                $null = [IO.Directory]::CreateDirectory($App)
                [IO.File]::WriteAllText($Existing, 'synthetic')
                [IO.File]::WriteAllText((Join-Path $App '.halo-reloaded'), 'Halo Reloaded launcher 1')
                if ($Case -eq 'installed') { [IO.File]::WriteAllText((Join-Path $App '.launcher-version'), '1.2.0') }
            }
            if ($Case -eq 'bad-pointer') { $Feed.Pointer += 'unexpected' }
            if ($Case -eq 'wrong-size') { $Feed.Pointer = "1.1.0 99 $Digest" }
            if ($Case -eq 'too-big') { $Feed.Pointer = "1.1.0 167772161 $Digest" }
            if ($Case -eq 'old-version') { $Feed.Pointer = $Feed.Pointer.Replace('1.1.0','1.0.0') }
            if ($Case -eq 'bad-hash') { $Feed.Bundle[0] = 0 }
            $Cancel = [Threading.ManualResetEvent]::new($Case -eq 'cancel')
            $Failure = $null
            try { Install-ReloadedLauncher $App }
            catch { $Failure = $_ }
            finally { $Cancel.Dispose() }
            $Success = $Case -in 'accept','installed','old-install'
            if ($Success -and $Failure) { throw $Failure }
            if (-not $Success -and (-not $Failure -or ($Starts | Where-Object { $_.Arguments -like '--upgrade-from*' }))) {
                throw "$Key $Case accepted a failed handoff"
            }
            if ($Success) {
                $Last = $Starts[-1]
                $EnvKey = $Key.ToUpperInvariant() + '_DATA'
                if ($Last.UseShellExecute -or $Last.Arguments -cne ('--upgrade-from ' + $Key + ' "' + $Entry + '"') -or
                    $Last.EnvironmentVariables[$EnvKey] -cne $GameData -or
                    ($Key -eq 'odst' -and $Last.EnvironmentVariables['ODST_PROFILES'] -cne $GameProfiles) -or
                    -not $Reports.Contains('INSTALLING')) { throw "$Key $Case did not preserve the handoff contract" }
                if ($Case -eq 'installed') {
                    if ($Feed.Requests -ne 0 -or $Starts.Count -ne 1 -or $Last.FileName -cne $Existing) { throw 'Redownloaded installed launcher' }
                } elseif ($Feed.Requests -ne 2 -or $Starts.Count -ne 2 -or $Starts[0].Arguments -cne '--check-package 1.1.0' -or
                          [IO.File]::Exists($Last.FileName)) { throw 'Unexpected download, smoke test or cleanup' }
            }
        }
        Write-Output "$Key passed $($Cases.Count) offline Windows handoff scenarios"
    }
} finally {
    $Absolute = [IO.Path]::GetFullPath($Fixture)
    if ((Split-Path $Absolute) -eq $Parent.TrimEnd('\') -and (Split-Path $Absolute -Leaf) -match '^Halo & ODST [0-9a-f]{32}$') {
        Remove-Item -LiteralPath $Absolute -Recurse -Force
    }
}
