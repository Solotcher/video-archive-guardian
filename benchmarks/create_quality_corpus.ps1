# VAG N4-07 - 실해상도 합성 품질 코퍼스 생성 + 측정 (next4 §3 N4-07)
# 근거: 160x90 합성 VMAF는 모델 스케일 밖(P1015 shortcut) - 1080p/1440p에서 재측정해
#       절대값 스케일과 false keeper preference(업스케일 vs 진짜 고해상도)를 실측한다.
# 원본 사용 금지: lavfi 합성 패턴만 사용한다. 대형 영상은 로컬 scratch 생성, Git 제외.
# 실행: pwsh benchmarks/create_quality_corpus.ps1 [-Scratch <dir>] [-SkipCreate]
# 결과: benchmarks/results/quality-corpus-N407.csv + 콘솔 요약
# 재현성: testsrc2는 결정적, anoisesrc는 seed 고정 - 동일 실행 시 동일 코퍼스.

param(
    [string]$Scratch = "",
    [switch]$SkipCreate
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $Scratch) { $Scratch = Join-Path $root "benchmarks\data\quality-n407" }
New-Item -ItemType Directory -Force -Path $Scratch, (Join-Path $root "benchmarks\results") | Out-Null

$ffmpeg = "ffmpeg"
$inv = [System.Globalization.CultureInfo]::InvariantCulture
$DUR = 60      # 초 - 10s 상한 샘플 대비 전체 길이 대표성 실측용
$SEED = 42     # anoisesrc seed - 재현 가능
$REF = Join-Path $Scratch "ref-1080p30-h264.mkv"
$csv = Join-Path $root "benchmarks\results\quality-corpus-N407.csv"

# ---------- 1. 원본 + 변형 생성 ----------
# 변형 목록: 이름 / ffmpeg -vf/-c:v 변형 / 목적
#  - recode-crf23·crf35 : 동일 해상도 재인코딩 품질 하락(온건/심각 - 블록)
#  - up-540p            : 540p 다운스케일 후 1080p 업스케일(가짜 고해상도 - keeper 오판 후보)
#  - framedrop          : 30fps 원본을 10fps 드롭 후 30fps 컨테이너(프레임 드롭)
#  - vfr                : setpts로 프레임 간격 가변화(VFR 시뮬레이션)
#  - blur               : gblur sigma=2 (초점 불량)
#  - audio-clip         : 비주얼 동일 + 오디오 +9dB 과증폭(클리핑)
#  - hevc·av1           : 코덱만 변경(동일 콘텐츠 - 코덱 무관성 확인)
#  - ref-1440p          : 진짜 고해상도 원본(2560x1440)
#  - text-scene         : drawtext 정지 텍스트 장면(텍스트 유사 장면 - 저정보 경계)
#  - ref-60fps          : 60fps 원본(프레임레이트 정규화 확인)
function New-Clip([string]$Name, [string[]]$ExtraArgs, [string]$Res = "1920x1080", [string]$Rate = "30") {
    $out = Join-Path $Scratch "$Name.mkv"
    if (Test-Path $out) { return $out }
    & $ffmpeg -y -hide_banner -loglevel error `
        -f lavfi -i "testsrc2=size=${Res}:rate=${Rate}:duration=${DUR}" `
        -f lavfi -i "anoisesrc=d=${DUR}:c=pink:r=48000:seed=${SEED}" `
        -map 0:v -map 1:a `
        -c:v libx264 -crf 18 -preset fast -pix_fmt yuv420p -c:a aac -b:a 128k `
        @ExtraArgs $out
    if ($LASTEXITCODE -ne 0) { throw "클립 생성 실패: $out" }
    return $out
}

$variants = [ordered]@{
    "ref-1080p30-h264" = @{ Res = "1920x1080"; Rate = "30"; Extra = @() }
    "recode-crf23"     = @{ From = $REF; Extra = @("-c:v", "libx264", "-crf", "23", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "recode-crf35"     = @{ From = $REF; Extra = @("-c:v", "libx264", "-crf", "35", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "up-540p"          = @{ From = $REF; Extra = @("-vf", "scale=960:540,scale=1920:1080:flags=lanczos", "-c:v", "libx264", "-crf", "18", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "framedrop"        = @{ From = $REF; Extra = @("-vf", "fps=10,fps=30", "-c:v", "libx264", "-crf", "18", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "vfr"              = @{ From = $REF; Extra = @("-vf", "setpts=N/(30*TB)+between(mod(N\,100)\,0\,1)*0.5/TB", "-c:v", "libx264", "-crf", "18", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "blur"             = @{ From = $REF; Extra = @("-vf", "gblur=sigma=2", "-c:v", "libx264", "-crf", "18", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "audio-clip"       = @{ From = $REF; Extra = @("-af", "volume=9dB", "-c:v", "copy", "-c:a", "aac", "-b:a", "128k") }
    "hevc"             = @{ From = $REF; Extra = @("-c:v", "libx265", "-crf", "22", "-preset", "fast", "-pix_fmt", "yuv420p", "-c:a", "copy", "-tag:v", "hvc1") }
    "av1"              = @{ From = $REF; Extra = @("-c:v", "libsvtav1", "-crf", "25", "-preset", "8", "-pix_fmt", "yuv420p", "-c:a", "copy") }
    "ref-1440p"        = @{ Res = "2560x1440"; Rate = "30"; Extra = @() }
    "text-scene"       = @{ Res = "1920x1080"; Rate = "30"; Extra = @("-vf", "drawtext=fontfile='C\:/Windows/Fonts/arial.ttf':text='VAG N4-07':fontsize=72:fontcolor=white:x=100:y=100:box=1:boxcolor=black@0.5") }
    "ref-60fps"        = @{ Res = "1920x1080"; Rate = "60"; Extra = @() }
}

if (-not $SkipCreate) {
    # 원본 먼저(변형의 입력)
    New-Clip "ref-1080p30-h264" @() | Out-Null
    foreach ($name in $variants.Keys) {
        $v = $variants[$name]
        if ($v.Contains("From")) {
            $out = Join-Path $Scratch "$name.mkv"
            if (Test-Path $out) { continue }
            & $ffmpeg -y -hide_banner -loglevel error -i $REF @($v.Extra) $out
            if ($LASTEXITCODE -ne 0) { throw "변형 생성 실패: $out" }
        } else {
            New-Clip $name $v.Extra $v.Res $v.Rate | Out-Null
        }
        Write-Host "[생성] $name"
    }
    Write-Host "[생성 완료] 변형 $($variants.Count)개 x ${DUR}s -> $Scratch"
}

# ---------- 2. 측정 (QualityMeasurer와 동일 정규화: min 해상도 scale + fps=30 + libvmaf 기본 모델) ----------
function Get-Vmaf([string]$Ref, [string]$Dist) {
    $err = & $ffmpeg -hide_banner -v info `
        -i $Ref -i $Dist `
        -lavfi "[0:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[a];[1:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[b];[a][b]libvmaf" `
        -f null - 2>&1
    $m = [regex]::Matches(($err -join "`n"), "VMAF score:\s*(-?\d+(?:\.\d+)?)")
    if ($m.Count -eq 0) { return $null }
    $v = [double]$m[$m.Count - 1].Groups[1].Value
    # N4-07 결함 감지 — libvmaf(ffmpeg 9.0.1) 스코어링 결함: 내부 PSNR 34~36dB 쌍에서
    # VMAF 99.7~100 포화(adm2>1 이상치 동반). 임계 이상은 결함 지문으로 취급(QualityMeasurer.VmafIsDefect 동일).
    if ($v -ge 99.95) { Write-Warning "VMAF 결함 의심(>=99.95): $v — 신뢰 불가, QualityMeasurer는 fail closed" }
    return $v
}
function Get-FilterMean([string]$File, [string]$Label) {
    $err = & $ffmpeg -hide_banner -v info -i $File -vf "blockdetect,blurdetect" -f null - 2>&1
    $m = [regex]::Matches(($err -join "`n"), [regex]::Escape($Label) + "\s*(-?\d+(?:\.\d+)?)")
    if ($m.Count -eq 0) { return $null }
    return [double]$m[$m.Count - 1].Groups[1].Value
}
function Get-Audio([string]$File) {
    $err = & $ffmpeg -hide_banner -v info -i $File -af "volumedetect" -f null - 2>&1
    $t = $err -join "`n"
    $peak = [regex]::Match($t, "max_volume:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value
    $mean = [regex]::Match($t, "mean_volume:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value
    return [pscustomobject]@{ PeakDb = if ($peak) { [double]$peak } else { $null }; MeanDb = if ($mean) { [double]$mean } else { $null } }
}

$ffVer = (& $ffmpeg -version | Select-Object -First 1) -replace "^ffmpeg version ", ""
$rows = @()
foreach ($name in $variants.Keys) {
    if ($name -eq "ref-1080p30-h264") { continue }
    $dist = Join-Path $Scratch "$name.mkv"
    if (-not (Test-Path $dist)) { Write-Warning "변형 없음 - 건너뜀: $name"; continue }
    Write-Host "[측정] ref-1080p30-h264 vs $name ..."
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $vmaf = Get-Vmaf $REF $dist
    $block = Get-FilterMean $dist "block mean:"
    $blur = Get-FilterMean $dist "blur mean:"
    $audio = Get-Audio $dist
    $refBlock = Get-FilterMean $REF "block mean:"
    $refBlur = Get-FilterMean $REF "blur mean:"
    $sw.Stop()
    $rows += [pscustomobject]@{
        variant = $name; vmaf = $vmaf; block = $block; blur = $blur
        ref_block = $refBlock; ref_blur = $refBlur
        audio_peak_db = $audio.PeakDb; audio_mean_db = $audio.MeanDb
        measure_s = [math]::Round($sw.Elapsed.TotalSeconds, 1)
        norm = "min-res scale + fps=30"; vmaf_model = "vmaf_v0.6.1(libvmaf 기본)"; ffmpeg = $ffVer
    }
}

# 원본 자체 기준 행(블록/블러/오디오 참조값)
$refAudio = Get-Audio $REF
$rows = @([pscustomobject]@{
    variant = "ref-1080p30-h264(원본)"; vmaf = ""; block = $refBlock; blur = $refBlur
    ref_block = $refBlock; ref_blur = $refBlur
    audio_peak_db = $refAudio.PeakDb; audio_mean_db = $refAudio.MeanDb
    measure_s = 0; norm = "min-res scale + fps=30"; vmaf_model = "vmaf_v0.6.1(libvmaf 기본)"; ffmpeg = $ffVer
}) + $rows

$rows | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8
Write-Host "`n[완료] CSV: $csv"
$rows | Format-Table variant, vmaf, block, blur, audio_peak_db -AutoSize
