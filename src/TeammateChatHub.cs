using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2McpTeammate;

public sealed class ChatMessageEntry
{
    public long Id { get; init; }
    public string Role { get; init; } = "system"; // "player" | "assistant" | "system"
    public string Sender { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Tag { get; init; }
    public DateTimeOffset TimestampUtc { get; init; }
    public bool ReadByAgent { get; set; }
}

/// <summary>
/// In-process bidirectional chat hub between the in-game floating chat window and Antigravity over native MCP.
/// Zero external proxy, zero reverse proxy, zero extra process.
/// </summary>
public sealed class TeammateChatHub
{
    public static TeammateChatHub Instance { get; } = new();

    private const int MaxHistory = 200;

    private readonly object _lock = new();
    private readonly List<ChatMessageEntry> _messages = new();
    private long _nextId;
    private int _unreadForPlayer;
    private bool _pendingAutoExpand;

    public event Action? Changed;

    public int UnreadForPlayer
    {
        get { lock (_lock) return _unreadForPlayer; }
    }

    public bool HasUnreadPlayerMessages
    {
        get
        {
            lock (_lock)
                return _messages.Any(m => m.Role == "player" && !m.ReadByAgent);
        }
    }

    public bool ConsumePendingAutoExpand()
    {
        lock (_lock)
        {
            bool v = _pendingAutoExpand;
            _pendingAutoExpand = false;
            return v;
        }
    }

    public void MarkAllReadByPlayer()
    {
        bool changed = false;
        lock (_lock)
        {
            if (_unreadForPlayer > 0)
            {
                _unreadForPlayer = 0;
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public ChatMessageEntry AddPlayerMessage(string text, string sender = "你")
    {
        text = (text ?? "").Trim();
        if (string.IsNullOrEmpty(text))
            throw new ArgumentException("Chat message cannot be empty.");

        ChatMessageEntry entry;
        lock (_lock)
        {
            entry = new ChatMessageEntry
            {
                Id = ++_nextId,
                Role = "player",
                Sender = string.IsNullOrWhiteSpace(sender) ? "你" : sender.Trim(),
                Text = text,
                TimestampUtc = DateTimeOffset.UtcNow,
                ReadByAgent = false
            };
            AppendLocked(entry);
        }

        RaiseChanged();
        VirtualTeammateManager.Instance.NotifyStateChanged("player_chat");
        return entry;
    }

    public ChatMessageEntry AddAssistantMessage(string text, string? sender = null, string? tag = null, bool autoExpand = false)
    {
        text = (text ?? "").Trim();
        if (string.IsNullOrEmpty(text))
            throw new ArgumentException("Chat message cannot be empty.");

        ChatMessageEntry entry;
        lock (_lock)
        {
            entry = new ChatMessageEntry
            {
                Id = ++_nextId,
                Role = "assistant",
                Sender = string.IsNullOrWhiteSpace(sender) ? ModEntry.Config.DefaultTeammateName : sender.Trim(),
                Text = text,
                Tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim(),
                TimestampUtc = DateTimeOffset.UtcNow,
                ReadByAgent = true
            };
            AppendLocked(entry);
            _unreadForPlayer++;
            if (autoExpand)
                _pendingAutoExpand = true;
        }

        RaiseChanged();
        return entry;
    }

    public void AddSystemLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        lock (_lock)
        {
            var entry = new ChatMessageEntry
            {
                Id = ++_nextId,
                Role = "system",
                Sender = "系统",
                Text = text.Trim(),
                TimestampUtc = DateTimeOffset.UtcNow,
                ReadByAgent = true
            };
            AppendLocked(entry);
        }

        RaiseChanged();
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            _messages.Clear();
            _unreadForPlayer = 0;
        }
        RaiseChanged();
    }

    public IReadOnlyList<ChatMessageEntry> GetSnapshot(bool includeSystem = true)
    {
        lock (_lock)
        {
            return (includeSystem ? _messages : _messages.Where(m => m.Role != "system"))
                .Select(Clone)
                .ToList();
        }
    }

    public IReadOnlyList<ChatMessageEntry> GetUnreadPlayerMessages(bool markRead)
    {
        bool markedAny = false;
        List<ChatMessageEntry> result;
        lock (_lock)
        {
            result = new List<ChatMessageEntry>();
            foreach (var m in _messages)
            {
                if (m.Role == "player" && !m.ReadByAgent)
                {
                    if (markRead)
                    {
                        m.ReadByAgent = true;
                        markedAny = true;
                    }
                    result.Add(Clone(m));
                }
            }
        }

        if (markedAny) RaiseChanged();
        return result;
    }

    public IReadOnlyList<ChatMessageEntry> ReadMessages(long sinceId = 0, bool onlyUnread = false, bool markRead = true, int limit = 30, bool includeSystem = false)
    {
        limit = Math.Clamp(limit, 1, 100);
        bool markedAny = false;
        List<ChatMessageEntry> result;
        lock (_lock)
        {
            IEnumerable<ChatMessageEntry> q = _messages.Where(m => m.Id > sinceId);
            if (!includeSystem)
                q = q.Where(m => m.Role != "system");
            if (onlyUnread)
                q = q.Where(m => m.Role == "player" && !m.ReadByAgent);

            var selected = q.TakeLast(limit).ToList();
            result = new List<ChatMessageEntry>(selected.Count);
            foreach (var m in selected)
            {
                if (markRead && m.Role == "player" && !m.ReadByAgent)
                {
                    m.ReadByAgent = true;
                    markedAny = true;
                }
                result.Add(Clone(m));
            }
        }

        if (markedAny) RaiseChanged();
        return result;
    }

    public object BuildChatSummaryForMcp(bool markUnreadRead = false, bool includeRecent = true)
    {
        var unread = GetUnreadPlayerMessages(markRead: markUnreadRead);
        if (!includeRecent)
        {
            return new
            {
                unread_player_count = unread.Count,
                unread_player_messages = unread.Count > 0 ? unread.Select(SerializeEntry).ToList() : null
            };
        }

        var recent = ReadMessages(sinceId: 0, onlyUnread: false, markRead: false, limit: 8, includeSystem: false);
        return new
        {
            unread_player_count = unread.Count,
            unread_player_messages = unread.Select(SerializeEntry).ToList(),
            recent_messages = recent.Select(SerializeEntry).ToList()
        };
    }

    public static object SerializeEntry(ChatMessageEntry m) => new
    {
        id = m.Id,
        role = m.Role,
        sender = m.Sender,
        text = m.Text,
        tag = m.Tag,
        timestamp_utc = m.TimestampUtc.ToString("O"),
        read_by_agent = m.ReadByAgent
    };

    private void AppendLocked(ChatMessageEntry entry)
    {
        _messages.Add(entry);
        if (_messages.Count > MaxHistory)
            _messages.RemoveRange(0, _messages.Count - MaxHistory);
    }

    private static ChatMessageEntry Clone(ChatMessageEntry m) => new()
    {
        Id = m.Id,
        Role = m.Role,
        Sender = m.Sender,
        Text = m.Text,
        Tag = m.Tag,
        TimestampUtc = m.TimestampUtc,
        ReadByAgent = m.ReadByAgent
    };

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch { }
    }
}
