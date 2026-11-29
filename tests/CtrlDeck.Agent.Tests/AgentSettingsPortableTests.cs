using CtrlDeck.Agent;
using Xunit;

namespace CtrlDeck.Agent.Tests;

public class AgentSettingsPortableTests
{
    [Fact]
    public void Uses_exe_folder_when_agent_json_is_next_to_the_exe()
    {
        var dir = Directory.CreateTempSubdirectory("ctrldeck-portable-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "agent.json"), "{}");
            Assert.Equal(Path.TrimEndingDirectorySeparator(dir.FullName),
                AgentSettings.ResolveDataDir(dir.FullName + Path.DirectorySeparatorChar));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Falls_back_to_local_app_data()
    {
        var dir = Directory.CreateTempSubdirectory("ctrldeck-installed-");
        try
        {
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CtrlDeck");
            Assert.Equal(expected, AgentSettings.ResolveDataDir(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
