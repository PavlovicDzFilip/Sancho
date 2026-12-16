# Publishes Sancho to %LOCALAPPDATA%\Programs\Sancho and adds that folder to the user PATH.
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\Sancho\Sancho.csproj'
$installDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Sancho'

dotnet publish $project -c Release -r win-x64 --self-contained false -o $installDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

# Read and write the registry value directly: [Environment]::SetEnvironmentVariable would turn the
# REG_EXPAND_SZ Path into REG_SZ and expand its %VARIABLES% for good.
$environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
$path = [string]$environment.GetValue('Path', '', 'DoNotExpandEnvironmentNames')
$entries = @($path -split ';' | Where-Object { $_ })
$alreadyOnPath = $entries | Where-Object { [Environment]::ExpandEnvironmentVariables($_).TrimEnd('\') -eq $installDir }
if (-not $alreadyOnPath) {
    $environment.SetValue('Path', (($entries + $installDir) -join ';'), 'ExpandString')
    # Tell running programs such as Explorer that the environment changed, so new terminals get the new PATH.
    Add-Type -Namespace Sancho -Name Native -MemberDefinition '
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);'
    $result = [UIntPtr]::Zero
    [Sancho.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result) | Out-Null
    Write-Host "Added $installDir to your PATH."
}
$environment.Close()

Write-Host 'Sancho is installed. Open a new terminal and run: sancho'
