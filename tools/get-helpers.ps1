# Fetches the two programs KUDUPACK brings along for locked files, each pinned to one version and checked by its
# SHA-256 before anything is taken out of it:
#   GnuPG for Windows (OpenPGP, .gpg) from gnupg.org: the "simple installer", whose own files are taken out with 7-Zip.
#     Its signature was checked once by hand against GnuPG's release key (Werner Koch, dist signing 2020,
#     6DAA 6E64 A76D 2840 571B 4902 5288 97B8 2640 3ADA), and the checksum matches gnupg.org's list.
#   age (.age) from its GitHub releases; its Sigsum proof was checked once by hand (see age's SIGSUM.md).
# They land in helpers\ (not kept in git), which the build copies next to KUDUPACK.exe.
# With -SourceTo <folder>, only GnuPG's matching source code is fetched there instead (its signature checked the same
# way), to be published beside each release as GnuPG's licence asks.
# To move to a newer version: change the addresses and checksums here, and the version in THIRD-PARTY-NOTICES.txt.
param([string]$Out = (Join-Path $PSScriptRoot '..\helpers'), [string]$SourceTo)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$gnupg = @{
  Url = 'https://www.gnupg.org/ftp/gcrypt/binary/gnupg-w32-2.5.24_20260923.exe'
  Sha256 = 'ea6f9dee2cccd83287432625b8b399173805add81d27067fcaf019c0c4da1ad8'
}
$gnupgSource = @{
  Url = 'https://www.gnupg.org/ftp/gcrypt/gnupg/gnupg-w32-2.5.24_20260923.tar.xz'
  Sha256 = '4d18ae79e3a787ceab011f27c1557f407f6ba45e467d483c01434f0dd5fa115a'
}
$age = @{
  Url = 'https://github.com/FiloSottile/age/releases/download/v1.3.2/age-v1.3.2-windows-amd64.zip'
  Sha256 = 'f48d8f8f9ebe903ab5027ed067652f2cc1db94bc206976430133b905dcd8e8c7'
}

function Get-Checked($what, $file) {
  for ($try = 1; ; $try++) {
    try { Invoke-WebRequest -Uri $what.Url -OutFile $file -UseBasicParsing; break }
    catch { if ($try -ge 4) { throw }; Start-Sleep -Seconds (5 * $try) }
  }
  $hash = (Get-FileHash -Algorithm SHA256 $file).Hash.ToLowerInvariant()
  if ($hash -ne $what.Sha256) { throw "$($what.Url) isn't the file expected (SHA-256 $hash). Nothing was taken out of it." }
}

if ($SourceTo) {
  New-Item -ItemType Directory -Force $SourceTo | Out-Null
  $file = Join-Path $SourceTo ($gnupgSource.Url -split '/')[-1]
  Get-Checked $gnupgSource $file
  Write-Host "GnuPG's source code: $file"
  exit 0
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('kudupack-helpers-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $work | Out-Null
try {
  if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
  New-Item -ItemType Directory -Force "$Out\gnupg\bin", "$Out\gnupg\share\gnupg", "$Out\age" | Out-Null

  # GnuPG: the installer is unpacked with 7-Zip (the runner has it; elsewhere it must be installed).
  Get-Checked $gnupg "$work\gnupg.exe"
  $7z = (Get-Command 7z -ErrorAction SilentlyContinue).Source
  if (-not $7z) { $7z = Join-Path $env:ProgramFiles '7-Zip\7z.exe' }
  if (-not (Test-Path $7z)) { throw "7-Zip is needed to take GnuPG out of its installer." }
  & $7z x -y "-o$work\gnupg" "$work\gnupg.exe" | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "7-Zip couldn't take GnuPG out of its installer (exit code $LASTEXITCODE)." }
  # The installer keeps second copies named .tmp for replacing files in use; only the real ones are wanted.
  Get-ChildItem "$work\gnupg\bin" -File | Where-Object { $_.Extension -in '.exe', '.dll' } |
    Copy-Item -Destination "$Out\gnupg\bin"
  Copy-Item "$work\gnupg\share\gnupg\*" "$Out\gnupg\share\gnupg"
  Copy-Item "$work\gnupg\README.txt" "$Out\gnupg\README.txt"
  foreach ($must in 'gpg.exe', 'gpg-agent.exe', 'gpgconf.exe', 'pinentry-basic.exe', 'keyboxd.exe') {
    if (-not (Test-Path "$Out\gnupg\bin\$must")) { throw "GnuPG's $must wasn't in its installer." }
  }

  # age: age.exe, and the helper that takes a password without a console window (age-plugin-batchpass).
  Get-Checked $age "$work\age.zip"
  Expand-Archive "$work\age.zip" "$work\age"
  foreach ($f in 'age.exe', 'age-plugin-batchpass.exe', 'LICENSE') { Copy-Item "$work\age\age\$f" "$Out\age\$f" }

  Get-ChildItem -Recurse $Out -File | ForEach-Object { "{0,10:N0}  {1}" -f $_.Length, $_.FullName.Substring((Resolve-Path $Out).Path.Length + 1) }
}
finally {
  Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
