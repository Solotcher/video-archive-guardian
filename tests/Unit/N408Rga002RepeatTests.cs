using Archive.Application;
using Archive.Storage;
using System.Text.RegularExpressions;

namespace Unit;

/// <summary>
/// N4-08 — RGA-002 rename PoC 간헐 실패 정밀 실측(next4 §125).
/// - 단독 반복 20회: 백오프 재시도 없이 1회 시도의 실제 성공/실패율과 Win32 오류 코드를 기록한다 —
///   기존 PoC 테스트의 5회 백오프는 간헐 실패를 숨기므로 실측에서는 제거한다
///   (next4 §125 "실패 원인을 재시도로 숨기지 않는다").
/// - 각 회차는 새 파일(자체 생성 scratch)만 대상으로 한다 — 실제 방송 원본·사용자 파일 미접근.
/// - 관측 항목: 성공/실패 횟수, 실패 시 Win32Error, 파일·핸들 상태(경로 잔존 여부), 경과 시간.
/// - 환경 조치(백신 예외 등)는 수행하지 않는다 — 관측만 하고 원인은 추정으로 기록하지 않는다.
/// </summary>
public class N408Rga002RepeatTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n408rga", Guid.NewGuid().ToString("N"));
    private const int Repetitions = 20;

    public N408Rga002RepeatTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void RGA002_rename_PoC를_백오프_없이_20회_반복_실측한다()
    {
        var successes = 0;
        var failures = new List<string>();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        for (var i = 0; i < Repetitions; i++)
        {
            var source = Path.Combine(_root, $"rga002-{i:D2}.mkv");
            var target = Path.Combine(_root, $"rga002-{i:D2}-renamed.mkv");
            File.WriteAllBytes(source, new byte[] { 1, 2, 3, (byte)i });
            // 생성 직후 존재 확인 — 파일 소실 시 생성 단계(예: 실시간 검사 격리) 결함으로 분류
            if (!File.Exists(source))
            {
                failures.Add($"회차{i:D2}: 생성 직후 source 소실 — 생성 단계 간섭 의심");
                continue;
            }

            var fsIdBefore = ExactHasher.GetFsFileId(source);
            var renamed = false;
            var win32Error = "";
            try
            {
                // 핸들을 rename 직후 닫는다 — 검증(ID 재조회)은 닫힘 후 수행한다.
                // 1차 실측: 핸들이 살아 있는 동안 target ID 조회가 고빈도 실패(11/18·250ms 후에도 null) —
                // 검증 순서 결함과 환경 문제를 구분하기 위해 수명 분리(next4 §125 관측 정합성).
                using (var handle = NativeFileId.OpenWithDeleteAccess(source))
                {
                    renamed = NativeFileId.RenameByHandle(handle, target);
                }
            }
            catch (IOException ex)
            {
                // Win32Error 코드 추출 — 실패 원인 관측(재시도로 숨기지 않음)
                win32Error = Regex.Match(ex.Message, @"Win32Error=(\d+)").Groups[1].Value;
                if (win32Error.Length == 0)
                {
                    win32Error = $"no-code:{ex.GetType().Name}";
                }
            }

            if (renamed)
            {
                successes++;
                // 동일 파일 객체 보존 검증(핸들 기반 rename의 핵심 계약) — 실패도 회차 기록 후 계속
                // (Assert 즉시 중단은 나머지 회차 관측을 잃는다 — 실측은 20회 전체 관측이 목적)
                var idAfter = ExactHasher.GetFsFileId(target);
                if (idAfter is null)
                {
                    // N4-08 — 파일 소실 경로 추적: 디렉터리 전체 열거(어디로 갔는지), Win32 오류 확정
                    var all = Directory.Exists(_root) ? string.Join(",", Directory.GetFiles(_root).Select(Path.GetFileName)) : "(디렉터리 없음)";
                    failures.Add($"회차{i:D2}: rename 후 target 소실 — 진단 오류 오버로드로 재확인, 디렉터리=[{all}] 원본존재={File.Exists(source)}");
                }
                else if (idAfter != fsIdBefore)
                {
                    failures.Add($"회차{i:D2}: 파일 객체 불일치 before={fsIdBefore} after={idAfter}");
                }
                else if (File.Exists(source))
                {
                    failures.Add($"회차{i:D2}: rename 후 원본 경로 잔존");
                }
            }
            else
            {
                var state = $"회차{i:D2}: 실패({win32Error}) 원본잔존={File.Exists(source)} 목적지={File.Exists(target)}";
                failures.Add(state);
            }
        }
        sw.Stop();

        var summary = $"단독 {Repetitions}회: 성공 {successes}, 실패 {failures.Count}, 경과 {sw.Elapsed.TotalSeconds:F1}s\n  "
            + string.Join("\n  ", failures);

        // 보고 — 간헐 실패 실측은 결함 상태 기록이다: 모든 회차를 관측하고 summary로 남긴다.
        // 성공 20회면 통과, 실패 있으면 실측 FAIL로 기록한다(재시도로 숨기지 않음 — next4 §125).
        Assert.True(failures.Count == 0, summary);
    }
}
