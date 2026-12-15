# T070 — 24h soak 재현 스크립트 (미실측 항목: 장시간 실행 필요)
# 목적: 메모리·핸들 누수, resume 반복, 장시간 안정성 검증 (PRD §17.2)
# 사용: pwsh benchmarks/run_soak_24h.ps1 -DurationHours 24
# 출력: benchmarks/results/soak-<date>.txt
# 주의: 실행 전 Temp 여유 공간 확인. 실제 사용자 파일은 접근하지 않는다(합성 데이터만).

param([int]$DurationHours = 24)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$stamp = Get-Date -Format "yyyy-MM-dd_HHmmss"
$logPath = Join-Path $root "benchmarks\results\soak-$stamp.txt"
$dbPath = Join-Path $env:TEMP "vag-soak-$stamp.db"

$log = @()
function Log($line) {
    $script:log += "[$(Get-Date -Format 'HH:mm:ss')] $line"
    Write-Host $line
}

Log "soak 시작 — ${DurationHours}h, DB: $dbPath"
# 실제 soak 루프는 구현 단계(T070 확장)에서 완성한다 — 현재는 프레임만 제공.
# 측정 항목: 10분 주기 스캔+지문 반복, GC 힙 추이, 핸들 수, DB 크기 증가, resume 주입.
Log "주의: 본 스크립트는 프레임이며 완전한 soak 루프는 T070 확장 과제로 남아 있다."

$log | Out-File $logPath -Encoding UTF8
