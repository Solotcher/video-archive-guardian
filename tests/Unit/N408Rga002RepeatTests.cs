using Archive.Application;
using Archive.Storage;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Unit;

/// <summary>
/// N4-08 — RGA-002 rename PoC 정밀 실측(next4 §125).
/// - 백오프 재시도 없이 1회 시도의 실제 성공/실패율과 Win32 오류 코드를 기록한다 —
///   기존 PoC의 5회 백오프는 간헐 실패를 숨긴다.
/// - 1차 실측: rename "성공" 후 실제 파일명 뒤 쓰레기 바이트(이름 손상) 10~13/20,
///   rename 실패(Win32Error=123) 2~3/20 — 실패 시 원본 잔존(안전 계약 유지).
/// - 근본 원인(NUL 종결 누락) 수정 후: 이름 손상 0건·신원/SHA-256/원본·목적지 검증.
/// - 각 회차는 새 파일(자체 생성 scratch)만 대상 — 실제 원본 미접근.
/// - 환경 조치(백신 예외 등)는 수행하지 않는다 — 관측만 하고 원인은 추정으로 기록하지 않는다.
/// </summary>
public class N408Rga002RepeatTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n408rga", Guid.NewGuid().ToString("N"));

    public N408Rga002RepeatTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        TestTemp.RemoveOwn(_root);
    }

    /// <summary>파일명 변형 — 한글·영문·특수문자·긴 이름(Windows 유효 문자만).</summary>
    private static string VariantName(int index, string label)
    {
        var slot = index % 5;
        if (slot == 1)
        {
            return $"방송녹화-{index:D4}-한글테스트.mkv";                 // 한글
        }
        if (slot == 2)
        {
            return $"rec[{index} #test]_(final){{v}}.mkv";            // 특수문자(유효)
        }
        if (slot == 3)
        {
            return $"{new string('긴', 180)}-{index:D4}.mkv";          // 180자급 긴 이름
        }
        if (slot == 4)
        {
            return $"ABC_{index:D4}_UpPeR-lOwEr.MKV";                 // 영문 대소문자
        }
        return $"{label}-{index:D4}.mkv";                             // 영문 기본
    }

    /// <summary>회차 반복 코어 — 이름 정확성·신원·SHA-256·원본/목적지 상태 검증. 결함 관측 목록 반환.</summary>
    private List<string> RunRenameRepetitions(int repetitions, string label)
    {
        var problems = new List<string>();
        for (var i = 0; i < repetitions; i++)
        {
            var name = VariantName(i, label);
            var source = Path.Combine(_root, name);
            File.WriteAllBytes(source, new byte[] { 1, 2, 3, (byte)(i % 256) });
            var shaBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
            var fsIdBefore = ExactHasher.GetFsFileId(source);
            if (fsIdBefore is null)
            {
                problems.Add($"회차{i}: 사전 ID 조회 실패(null)");
                continue;
            }

            // ChangeExtension — .MKV 대문자 확장자도 교체(Replace(".mkv")는 대문자 불일치 — 1차 관측 결함)
            var target = Path.Combine(_root, Path.ChangeExtension(name, "-renamed.mkv"));
            var renamed = false;
            var win32Error = "";
            try
            {
                using (var handle = NativeFileId.OpenWithDeleteAccess(source))
                {
                    renamed = NativeFileId.RenameByHandle(handle, target);
                }
            }
            catch (IOException ex)
            {
                win32Error = Regex.Match(ex.Message, @"Win32Error=(\d+)").Groups[1].Value;
            }

            if (!renamed)
            {
                problems.Add($"회차{i}: rename 실패({win32Error}) 원본잔존={File.Exists(source)}");
                continue;
            }
            if (!File.Exists(target))
            {
                var actual = Directory.GetFiles(_root).Select(Path.GetFileName)
                    .FirstOrDefault(n => n.Contains(Path.GetFileNameWithoutExtension(name), StringComparison.Ordinal));
                var hex = actual is null ? "(없음)" : string.Join(" ", actual.Select(c => ((int)c).ToString("X4")));
                problems.Add($"회차{i}: 의도 이름 부재 — 실제=[{actual ?? "(없음)"}] hex=[{hex}]");
                continue;
            }
            if (File.Exists(source))
            {
                problems.Add($"회차{i}: rename 후 원본 경로 잔존");
            }
            var idAfter = ExactHasher.GetFsFileId(target);
            if (idAfter != fsIdBefore)
            {
                problems.Add($"회차{i}: 파일 신원 불일치 before={fsIdBefore} after={idAfter}");
            }
            var shaAfter = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)));
            if (shaAfter != shaBefore)
            {
                problems.Add($"회차{i}: SHA-256 불일치");
            }
        }
        return problems;
    }

    /// <summary>수정 후 반복 실측 — 100회, 파일명 변형(한글·영문·특수문자·긴 이름) 포함. 결함 0건이어야 한다.</summary>
    [Fact]
    public void RGA002_rename은_100회_반복에서_이름_손상이_0건이다()
    {
        var problems = RunRenameRepetitions(100, "repeat100");
        Assert.True(problems.Count == 0, $"결함 {problems.Count}건:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>1,000회 반복 실측 — 대규모 재현율 확인(부하 테스트 — Load 카테고리).</summary>
    [Fact]
    [Trait("Category", "Load")]
    public void RGA002_rename은_1000회_반복에서_이름_손상이_0건이다()
    {
        var problems = RunRenameRepetitions(1_000, "repeat1000");
        Assert.True(problems.Count == 0, $"결함 {problems.Count}건:\n  " + string.Join("\n  ", problems.Take(20)));
    }

    /// <summary>1차 실측 형식 유지 — 20회, 백오프 없이 1회 시도의 성공/실패율 관측(수정 후 0건이어야 한다).</summary>
    [Fact]
    public void RGA002_rename_PoC를_백오프_없이_20회_반복_실측한다()
    {
        var problems = RunRenameRepetitions(20, "repeat20");
        Assert.True(problems.Count == 0, $"결함 {problems.Count}건:\n  " + string.Join("\n  ", problems));
    }
}
