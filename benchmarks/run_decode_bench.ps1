# VAG Phase 0 PoC - FFmpeg CPU vs D3D11VA 디코딩 경로 측정 (TASK-003)
# 근거: PRD §11.2 PoC 표의 최소 축소판. 실제 방송 원본을 절대 사용하지 않는다(lavfi 합성 패턴만).
# 실행: pwsh benchmarks/run_decode_bench.ps1
# 결과: benchmarks/results/decode-bench-<date>.csv, 요약은 docs/research/ffmpeg-decode-paths.md

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dataDir = Join-Path $root "benchmarks\data"
$stamp = Get-Date -Format "yyyy-MM-dd"
$resultDir = Join-Path $root "benchmarks\results\logs-$stamp"
New-Item -ItemType Directory -Force -Path $dataDir, $resultDir | Out-Null

$ffmpeg = "ffmpeg"
$RESOLUTIONS = @{ "720p" = "1280x720"; "1080p" = "1920x1080" }
$CODECS = @("h264", "hevc", "av1")
$DUR = 60          # 초
$FPS = 30
$FRAMES = $DUR * $FPS

# ---------- 1. 합성 데이터 생성 (testsrc2, 움직임 있는 패턴) ----------
function New-Clip($resName, $res, $codec) {
    $out = Join-Path $dataDir "${resName}_${codec}.mkv"
    if (Test-Path $out) { return $out }
    $encArgs = switch ($codec) {
        "h264" { @("-c:v", "libx264", "-crf", "20", "-preset", "fast", "-pix_fmt", "yuv420p") }
        "hevc" { @("-c:v", "libx265", "-crf", "22", "-preset", "fast", "-pix_fmt", "yuv420p") }
        "av1"  { @("-c:v", "libsvtav1", "-crf", "25", "-preset", "8", "-pix_fmt", "yuv420p") }
    }
    & $ffmpeg -y -hide_banner -loglevel error `
        -f lavfi -i "testsrc2=size=${res}:rate=${FPS}:duration=${DUR}" `
        @encArgs $out
    if ($LASTEXITCODE -ne 0) { throw "클립 생성 실패: $out" }
    return $out
}

$clips = @{}
foreach ($rn in $RESOLUTIONS.Keys) { foreach ($c in $CODECS) { $clips["${rn}_${c}"] = New-Clip $rn $RESOLUTIONS[$rn] $c } }
Write-Host "[생성 완료] 클립 $($clips.Count)개 ($($DUR)s x $FPSfps = $FRAMES frames)"

# ---------- 2. 측정 ----------
function Invoke-Decode {
    param([string]$Label, [string[]]$FfmpegArgs, [string]$LogPath)
    $err = Join-Path $resultDir "$Label.err.log"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $ffmpeg -ArgumentList ($FfmpegArgs + @("-hide_banner")) `
        -NoNewWindow -Wait -PassThru -RedirectStandardError $err
    $sw.Stop()
    $log = Get-Content $err -Raw -ErrorAction SilentlyContinue
    # hwaccel 실패/폴백 감지 (ffmpeg는 hwaccel 초기화 실패 시 조용히 sw 폴백한다)
    $fallback = ($log -match "Failed setup for format") -or ($log -match "hwaccel.*error") -or ($log -match "Software level decoding")
    $hwUsed = $log -match "d3d11va"
    [PSCustomObject]@{
        label = $Label; path = ($FfmpegArgs -contains "d3d11va") ? "d3d11va" : "cpu"
        wall_s = [math]::Round($sw.Elapsed.TotalSeconds, 3)
        fps = ($FfmpegArgs -notmatch "frames:v") ? [math]::Round($FRAMES / $sw.Elapsed.TotalSeconds, 1) : ""
        exit_code = $p.ExitCode
        hwaccel_log = $hwUsed; fallback_detected = $fallback
    }
}

$REPEAT = 2
$results = @()
$seekTargets = @(0.10, 0.20, 0.30, 0.40, 0.50, 0.60, 0.70, 0.80, 0.90) + @(0.05, 0.35, 0.75)  # 12 지점

foreach ($rn in $RESOLUTIONS.Keys) {
    foreach ($c in $CODECS) {
        $clip = $clips["${rn}_${c}"]
        # (a) 연속 디코딩 (전체 1800프레임)
        foreach ($i in 1..$REPEAT) {
            $results += Invoke-Decode "${rn}_${c}_cont_cpu_$i" @("-loglevel", "info", "-hwaccel", "none", "-i", $clip, "-map", "0:v:0", "-f", "null", "-") (Join-Path $resultDir "log.txt")
            $results += Invoke-Decode "${rn}_${c}_cont_gpu_$i" @("-loglevel", "info", "-hwaccel", "d3d11va", "-i", $clip, "-map", "0:v:0", "-f", "null", "-") (Join-Path $resultDir "log.txt")
        }
        # (b) 희소-필터 (12프레임, 등간격 150프레임마다)
        foreach ($i in 1..$REPEAT) {
            $results += Invoke-Decode "${rn}_${c}_sparse_cpu_$i" @("-loglevel", "info", "-hwaccel", "none", "-i", $clip, "-map", "0:v:0", "-vf", "select='not(mod(n\,150))'", "-fps_mode", "passthrough", "-f", "null", "-") (Join-Path $resultDir "log.txt")
            $results += Invoke-Decode "${rn}_${c}_sparse_gpu_$i" @("-loglevel", "info", "-hwaccel", "d3d11va", "-i", $clip, "-map", "0:v:0", "-vf", "select='not(mod(n\,150))'", "-fps_mode", "passthrough", "-f", "null", "-") (Join-Path $resultDir "log.txt")
        }
    }
}

# (c) 희소-seek (대표: 720p h264, 12 지점 1프레임씩)
$clip = $clips["720p_h264"]
foreach ($hw in @("none", "d3d11va")) {
    $t0 = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($frac in $seekTargets) {
        $ss = [math]::Round($DUR * $frac, 2)
        & $ffmpeg -y -hide_banner -loglevel error -hwaccel $hw -ss $ss -i $clip -map 0:v:0 -frames:v 1 -f null - 2>$null
        if ($LASTEXITCODE -ne 0) { Write-Host "  [실패] seek $ss hw=$hw" }
    }
    $t0.Stop()
    $results += [PSCustomObject]@{ label = "720p_h264_seek12x_${hw}"; path = $hw; wall_s = [math]::Round($t0.Elapsed.TotalSeconds, 3); fps = ""; exit_code = 0; hwaccel_log = ""; fallback_detected = "" }
}

# ---------- 3. 결과 저장 ----------
$csv = Join-Path $root "benchmarks\results\decode-bench-$stamp.csv"
$results | Export-Csv $csv -NoTypeInformation -Encoding UTF8
Write-Host "`n[결과 CSV] $csv"
$results | Format-Table label, path, wall_s, fps, exit_code, hwaccel_log, fallback_detected -AutoSize

# ---------- 4. 지문 일관성: 1080p h264 희소 12프레임 PNG 추출 후 PSNR ----------
$pngCpu = Join-Path $dataDir "psnr_cpu"; $pngGpu = Join-Path $dataDir "psnr_gpu"
New-Item -ItemType Directory -Force -Path $pngCpu, $pngGpu | Out-Null
Remove-Item (Join-Path $pngCpu "*.png"), (Join-Path $pngGpu "*.png") -ErrorAction SilentlyContinue
$clip = $clips["1080p_h264"]
& $ffmpeg -y -hide_banner -loglevel error -hwaccel none    -i $clip -map 0:v:0 -vf "select='not(mod(n\,150))'" -fps_mode passthrough (Join-Path $pngCpu "f%03d.png")
& $ffmpeg -y -hide_banner -loglevel error -hwaccel d3d11va -i $clip -map 0:v:0 -vf "select='not(mod(n\,150))'" -fps_mode passthrough (Join-Path $pngGpu "f%03d.png")
$nCpu = (Get-ChildItem $pngCpu -Filter *.png).Count; $nGpu = (Get-ChildItem $pngGpu -Filter *.png).Count
Write-Host "`n[PSNR] CPU 프레임 ${nCpu}개 / GPU 프레임 ${nGpu}개"
if ($nCpu -gt 0 -and $nCpu -eq $nGpu) {
    $psnrOut = & $ffmpeg -hide_banner -i (Join-Path $pngCpu "f%03d.png") -i (Join-Path $pngGpu "f%03d.png") -lavfi "psnr" -f null - 2>&1
    ($psnrOut | Select-String "PSNR") | ForEach-Object { Write-Host $_.Line }
    ($psnrOut | Select-String "PSNR") | Out-File (Join-Path $root "benchmarks\results\psnr-1080p-h264-$stamp.txt") -Encoding UTF8
} else {
    Write-Host "  [경고] 프레임 수 불일치 또는 추출 실패 — PSNR 비교 불가 (결과에 기록)"
}
Write-Host "`n[완료] 로그: $resultDir"
