# VAG N4-08 후속(사용자 지시 §3) — libvmaf 스코어링 결함의 빌드 간 비교 실험
# 근거: gyan.dev 9.0.1에서 blur·up-540p 쌍 VMAF 100 포화(내부 PSNR 34dB) 재현 — N407 보고서.
# 목적: 대체 빌드(BtbN master)에서 동일 대조군을 측정해 결함이 빌드 고유인지 모델/로직 고유인지 분리.
#       입력 순서·프레임 동기화·모델 지정의 영향도 분리한다. 실행 파일 교체는 하지 않는다(별도 경로).
# 실행: pwsh benchmarks/compare-libvmaf-builds.ps1
# 결과: benchmarks/results/libvmaf-build-comparison-N408.csv

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$corpus = "C:\Users\User\AppData\Local\Temp\opencode\vag-n407"
$csv = Join-Path $root "benchmarks\results\libvmaf-build-comparison-N408.csv"

$builds = [ordered]@{
    "gyan-9.0.1" = "ffmpeg"   # PATH — 기존 동봉 경로(제품 기본값)
    "btbn-master" = "C:\Users\User\AppData\Local\Temp\opencode\vag-ffmpeg-alt\extracted\ffmpeg-master-latest-win64-gpl\bin\ffmpeg.exe"
}

# 대조군: 이름 / 참조 / 변형 / 예상
$cases = [ordered]@{
    "identical-reencode" = @{ Ref = "ref-1080p30-h264.mkv"; Dist = "recode-crf23.mkv"; Note = "동일 영상 재인코딩 — 기대 높음" }
    "blur-defect"        = @{ Ref = "ref-1080p30-h264.mkv"; Dist = "blur.mkv";          Note = "결함 케이스 — gyan에서 100 포화" }
    "upscale-defect"     = @{ Ref = "ref-1080p30-h264.mkv"; Dist = "up-540p.mkv";       Note = "결함 케이스 — gyan에서 99.7~100" }
    "different"          = @{ Ref = "smptebars-gen.mkv";    Dist = "testsrc2-gen.mkv";  Note = "서로 다른 영상 — 기대 낮음" }
}

# different 케이스용 5초 영상 생성(결정적 — lavfi)
$smpte = Join-Path $corpus "smptebars-gen.mkv"
$test2 = Join-Path $corpus "testsrc2-gen.mkv"
if (-not (Test-Path $smpte)) {
    & ffmpeg -y -hide_banner -loglevel error -f lavfi -i "smptebars=size=1920x1080:rate=30:duration=5" -c:v libx264 -pix_fmt yuv420p $smpte
    & ffmpeg -y -hide_banner -loglevel error -f lavfi -i "testsrc2=size=1920x1080:rate=30:duration=5" -c:v libx264 -pix_fmt yuv420p $test2
}

$rows = @()
foreach ($bname in $builds.Keys) {
    $ff = $builds[$bname]
    $ver = (& $ff -version | Select-Object -First 1)
    foreach ($cname in $cases.Keys) {
        $c = $cases[$cname]
        $ref = if ($c.Ref -like "*gen*") { Join-Path $corpus $c.Ref } else { Join-Path $corpus $c.Ref }
        $dist = Join-Path $corpus $c.Dist

        # 변인 1 — 기본 구성(scaled 10s, ref-first, 기본 모델)
        $args1 = @("-hide_banner", "-v", "info", "-t", "10", "-i", $ref, "-t", "10", "-i", $dist,
            "-lavfi", "[0:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[a];[1:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[b];[a][b]libvmaf", "-f", "null", "-")
        $err1 = (& $ff @args1 2>&1) -join "`n"
        $v1 = [regex]::Match($err1, "VMAF score:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value

        # 변인 2 — 입력 순서 교체(dist-first)
        $args2 = @("-hide_banner", "-v", "info", "-t", "10", "-i", $dist, "-t", "10", "-i", $ref,
            "-lavfi", "[0:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[a];[1:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[b];[a][b]libvmaf", "-f", "null", "-")
        $err2 = (& $ff @args2 2>&1) -join "`n"
        $v2 = [regex]::Match($err2, "VMAF score:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value

        # 변인 3 — 모델 명시(version=vmaf_v0.6.1)
        $args3 = @("-hide_banner", "-v", "info", "-t", "10", "-i", $ref, "-t", "10", "-i", $dist,
            "-lavfi", "[0:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[a];[1:v]scale=1920:1080,setpts=PTS-STARTPTS,fps=30[b];[a][b]libvmaf=model=version=vmaf_v0.6.1", "-f", "null", "-")
        $err3 = (& $ff @args3 2>&1) -join "`n"
        $v3 = [regex]::Match($err3, "VMAF score:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value

        # 변인 4 — 프레임 동기화 최소(setpts/fps 제거)
        $args4 = @("-hide_banner", "-v", "info", "-t", "10", "-i", $ref, "-t", "10", "-i", $dist,
            "-lavfi", "[0:v][1:v]libvmaf", "-f", "null", "-")
        $err4 = (& $ff @args4 2>&1) -join "`n"
        $v4 = [regex]::Match($err4, "VMAF score:\s*(-?\d+(?:\.\d+)?)").Groups[1].Value

        $rows += [pscustomobject]@{
            build = $bname; version = $ver; case = $cname; note = $c.Note
            vmaf_default = $v1; vmaf_dist_first = $v2; vmaf_model_explicit = $v3; vmaf_no_sync = $v4
        }
        Write-Host "[$bname/$cname] default=$v1 dist-first=$v2 model=$v3 no-sync=$v4"
    }
}

$rows | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8
Write-Host "`n[완료] CSV: $csv"
$rows | Format-Table build, case, vmaf_default, vmaf_dist_first, vmaf_model_explicit, vmaf_no_sync -AutoSize
