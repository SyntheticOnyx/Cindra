using static Cindra.Core.Localizer;
using System;
using System.Collections.Generic;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int LinkRefreshMs = 500;
        private long _linksShownAt;

        private void RefreshLinkIndicators()
        {
            if (Environment.TickCount64 - _linksShownAt >= LinkRefreshMs) UpdateLinkIndicators();
        }

        private void UpdateLinkIndicators()
        {
            var client = _client;
            if (client == null || LstMembers.ItemsSource is not IEnumerable<MemberItem> members) return;

            _linksShownAt = Environment.TickCount64;
            foreach (var member in members)
            {
                if (!client.TryGetLink(member.Id, out int ping, out int loss))
                {
                    member.SetLink(0, null);
                    continue;
                }

                int level = LinkLevel(ping, loss);
                if (member.LinkLevel > 0 && level > member.LinkLevel && LinkLevel(ping * 6 / 5, loss) < level)
                    level = member.LinkLevel;
                member.SetLink(level, T("members.linkTip", ping, loss));
            }
        }

        private static int LinkLevel(int ping, int loss) =>
            ping < 100 && loss < 3 ? 3 : ping < 200 && loss < 10 ? 2 : 1;
    }
}
