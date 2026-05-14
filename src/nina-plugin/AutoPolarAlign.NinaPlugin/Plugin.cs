using System.ComponentModel.Composition;
using NINA.Plugin.Interfaces;
using NINA.Plugin.ManifestDefinition;

namespace AutoPolarAlign.NinaPlugin;

[Export(typeof(IPluginManifest))]
public class Plugin : IPluginManifest
{
    public string Name           => "AutoPolarAlign";
    public string Identifier     => "com.fess9999.AutoPolarAlign";
    public string Author         => "fess9999";
    public string Homepage       => "";
    public string Repository     => "https://github.com/fess9999/AutoPolarAlign";
    public string ChangelogURL   => "";
    public string License        => "MIT";
    public string LicenseURL     => "";

    public IPluginVersion Version => new PluginVersion { Major = 1, Minor = 0, Patch = 0, Build = 0 };
    public IPluginVersion MinimumApplicationVersion => new PluginVersion { Major = 3, Minor = 0, Patch = 0, Build = 0 };

    public string[] Tags         => new[] { "polar alignment", "automation" };

    public IPluginInstallerDetails Installer    => null!;
    public IPluginDescription      Descriptions => null!;

    public Task Initialize() => Task.CompletedTask;
    public Task Teardown()   => Task.CompletedTask;
}
