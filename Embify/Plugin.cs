using System;
using System.Collections.Generic;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;

namespace Embify
{
    public sealed class Plugin : BasePlugin, IHasWebPages
    {
        public override string Name => "Embify";
        public override string Description => "Continuous music playback and an acoustic map of your library.";
        public override Guid Id => new Guid("e9f56c03-3e70-437f-a59c-69f41c47bda8");

        public IEnumerable<PluginPageInfo> GetPages()
        {
            yield return new PluginPageInfo { Name = "embify", DisplayName = "Music atlas",
                EmbeddedResourcePath = "Embify.Web.atlas.html", EnableInMainMenu = true, EnableInUserMenu = true, MenuIcon = "graphic_eq" };
            yield return new PluginPageInfo { Name = "embify.js", EmbeddedResourcePath = "Embify.Web.atlas.js" };
        }
    }
}
