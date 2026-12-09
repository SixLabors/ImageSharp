param(
  [Parameter(Mandatory, Position = 0)]
  [string]$os,
  [Parameter(Mandatory, Position = 1)]
  [string]$targetFramework,
  [Parameter(Mandatory, Position = 2)]
  [string]$platform,
  [Parameter(Mandatory, Position = 3)]
  [string]$codecov,
  [Parameter(Position = 4)]
  [string]$codecovProfile = 'Release'
)

$netFxRegex = '^net\d+'

if ($codecov -eq 'true') {

  # Allow toggling of profile to workaround any potential JIT errors caused by code injection.
  dotnet clean -c $codecovProfile
  dotnet test --collect "XPlat Code Coverage" --settings (Join-Path $PSScriptRoot 'tests' 'coverlet.runsettings') -c $codecovProfile -f $targetFramework /p:CodeCov=true
}
elseif ($platform -eq '-x86' -and $targetFramework -match $netFxRegex) {

  # xunit doesn't run on core with NET SDK 3.1+.
  # xunit doesn't actually understand -x64 as an option.
  #
  # xunit requires explicit path.
  Set-Location $env:XUNIT_PATH

  dotnet xunit --no-build -c Release -f $targetFramework ${fxVersion} $platform

  Set-Location $PSScriptRoot
}
else {

  # The workflow uploads tests/Images/ActualOutput when a job fails, so the diagnostic log must be written there.
  # Join-Path keeps the path valid on Linux and macOS, where a backslash is part of the file name.
  $diagLog = Join-Path $PSScriptRoot 'tests' 'Images' 'ActualOutput' 'diaglog.txt'

  # The TRX log records the duration of each test. The workflow uploads it to find slow tests.
  # --blame also writes its sequence file under this results folder. The workflow uploads the folder when a job fails.
  $timingResults = Join-Path $PSScriptRoot 'tests' 'TestTimings'
  dotnet test --no-build -c Release -f $targetFramework --blame --diag $diagLog --logger trx --results-directory $timingResults
}
