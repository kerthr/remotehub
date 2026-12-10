using RemoteHub.Core;
using Renci.SshNet;

namespace RemoteHub.Sessions;

/// <summary>
/// Connection through a jump host (like ssh -J): an SSH session to the jump server with a local
/// forward 127.0.0.1:random → target:port. Chains are allowed (the jump server may itself go through
/// another one), up to <see cref="MaxDepth"/> hops. Host keys are checked for every hop under the hop's
/// own name, so a jump host never makes a server "trusted" by itself.
/// </summary>
public sealed class JumpTunnel : IDisposable
{
    public const int MaxDepth = 4;

    readonly List<IDisposable> _parts = new();
    public string Host => "127.0.0.1";
    public int Port { get; private set; }
    /// <summary>"jump1 → jump2" for the status/log line.</summary>
    public string Route { get; private set; } = "";

    /// <summary>The saved session a session goes through, or null.</summary>
    public static SessionInfo JumpOf(SessionInfo s)
    {
        if (string.IsNullOrEmpty(s?.JumpSessionId)) return null;
        return Store.Root.AllSessions().FirstOrDefault(x => x.Id == s.JumpSessionId && x.Protocol == Protocol.SSH);
    }

    /// <summary>All jump servers of a session, nearest to this PC first. Throws on a loop or a missing server.</summary>
    public static List<SessionInfo> Chain(SessionInfo s)
    {
        var list = new List<SessionInfo>();
        var cur = s;
        while (!string.IsNullOrEmpty(cur.JumpSessionId))
        {
            var j = JumpOf(cur) ?? throw new InvalidOperationException(L.F("Промежуточный сервер для «{0}» не найден (сессия удалена или уже не SSH).", cur.Name));
            if (j == s || list.Contains(j)) throw new InvalidOperationException(L.T("Цепочка промежуточных серверов замкнута сама на себя."));
            list.Add(j);
            if (list.Count > MaxDepth) throw new InvalidOperationException(L.F("Слишком длинная цепочка промежуточных серверов (больше {0}).", MaxDepth));
            cur = j;
        }
        list.Reverse();
        return list;
    }

    /// <summary>Opens the chain for <paramref name="target"/> (blocking; call off the UI thread). Null if the session has no jump host.</summary>
    public static JumpTunnel Open(SessionInfo target)
    {
        var chain = Chain(target);
        if (chain.Count == 0) return null;
        var t = new JumpTunnel { Route = string.Join(" → ", chain.Select(c => c.Name)) };
        try
        {
            string viaHost = null; int viaPort = 0;
            for (int i = 0; i < chain.Count; i++)
            {
                var hop = chain[i];
                var next = i + 1 < chain.Count ? chain[i + 1] : target;
                var c = new SshClient(SshAuth.Build(hop, viaHost, viaPort));
                SshAuth.AttachHostKeyCheck(c, hop);
                if (hop.KeepAliveSec > 0) c.KeepAliveInterval = TimeSpan.FromSeconds(hop.KeepAliveSec);
                t._parts.Add(c);
                try { c.Connect(); }
                catch (Exception ex) { throw new InvalidOperationException(L.F("Промежуточный сервер «{0}»: {1}", hop.Name, SshAuth.FriendlyError(ex)), ex); }
                var fp = new ForwardedPortLocal("127.0.0.1", 0, next.Host, (uint)(next.Port > 0 ? next.Port : ProtocolInfo.DefaultPort(next.Protocol)));
                c.AddForwardedPort(fp);
                fp.Start();
                t._parts.Insert(0, fp);   // stop forwards before their clients
                viaHost = "127.0.0.1"; viaPort = (int)fp.BoundPort;
            }
            t.Port = viaPort;
            return t;
        }
        catch { t.Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var p in _parts)
        {
            try { if (p is ForwardedPort f) f.Stop(); } catch { }
            try { if (p is SshClient c && c.IsConnected) c.Disconnect(); } catch { }
            try { p.Dispose(); } catch { }
        }
        _parts.Clear();
    }
}
