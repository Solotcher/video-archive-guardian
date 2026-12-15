# T080 — 오프라인 배포 패키지 publish 스크립트 (PRD §19.1)
# 사용: pwsh scripts/publish-offline.ps1
# 출력: dist/ (self-contained win-x64) + dist/manifest-sha256.txt
# 주의: ffmpeg GPL 빌드는 번들하지 않는다(ADR-0005) — 배포용 LGPL 빌드 교체는 별도 승인 과제.

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

Write-Host "[publish] self-contained win-x64 (NuGet 로컬 캐시 사용 — 오프라인 동작 확인)"
dotnet publish (Join-Path $root "src/Archive.Desktop/Archive.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true `
    -o $dist --nologo
if ($LASTEXITCODE -ne 0) { throw "publish 실패" }

Write-Host "[manifest] SHA-256 기록"
$manifest = Join-Path $dist "manifest-sha256.txt"
$lines = Get-ChildItem $dist -File |
    Where-Object { $_.Name -ne "manifest-sha256.txt" } |
    ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)  $($_.Name)" }
$lines | Out-File $manifest -Encoding UTF8

Write-Host "[주의] ffmpeg(GPL v3)/fpcalc(LGPL)는 번들하지 않았다 — ADR-0005 참조."
Write-Host "       배포 시: LGPL 구성 FFmpeg 빌드 + fpcalc를 별도 승인 후 번들하고"
Write-Host "       THIRD_PARTY_NOTICES.md·licenses/를 패키지에 동봉한다."
Write-Host "[완료] dist/ — exe 존재 확인: $(Test-Path (Join-Path $dist 'Archive.Desktop.exe'))"
