using System.Security.AccessControl;
using Xunit.Abstractions;

namespace Unit;

public class ScratchAclTests
{
    private readonly ITestOutputHelper _out;
    public ScratchAclTests(ITestOutputHelper o) => _out = o;

    [Fact]
    public void Probe_ACL_denial()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vag-scratch4", Guid.NewGuid().ToString("N")));
        File.WriteAllBytes(Path.Combine(dir.FullName, "x.mkv"), new byte[] { 1 });
        var sec = dir.GetAccessControl();
        _out.WriteLine($"owner={sec.GetOwner(typeof(System.Security.Principal.NTAccount))}");
        sec.AddAccessRule(new FileSystemAccessRule(Environment.UserName,
            FileSystemRights.ListDirectory | FileSystemRights.Read, AccessControlType.Deny));
        dir.SetAccessControl(sec);
        string? err = null;
        try
        {
            var n = Directory.EnumerateFileSystemEntries(dir.FullName).Count();
            _out.WriteLine($"ENUM OK count={n}");
        }
        catch (Exception ex) { err = ex.GetType().Name; _out.WriteLine($"ENUM THREW {err}"); }
        Assert.True(true);
    }
}
