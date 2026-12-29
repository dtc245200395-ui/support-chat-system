(() => {
  const AGENT = "Minh Anh";
  const state = { hub: null, ok: false, list: [], sel: null, timer: null, tab: "all", unread: new Set() };
  const $ = (id) => document.getElementById(id);

  const COLORS = ["#6495c9", "#49b6b0", "#e08a4b", "#a06cd5", "#d9627d", "#5c9e5c"];
  const colorOf = (s) => COLORS[[...String(s)].reduce((a, ch) => a + ch.charCodeAt(0), 0) % COLORS.length];
  const initialOf = (name) => (String(name || "?").trim().split(/\s+/).pop()[0] || "?").toUpperCase();
  function ago(iso) {
    const m = Math.max(0, Math.floor((Date.now() - new Date(iso)) / 60000));
    if (m < 1) return "Vừa xong";
    if (m < 60) return `${m} phút`;
    if (m < 1440) return `${Math.floor(m / 60)} giờ`;
    return `${Math.floor(m / 1440)} ngày`;
  }
  const esc = (s) => String(s ?? "").replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
  const fmt = (iso) => (iso ? new Date(iso).toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" }) : "");

  function toast(msg) {
    const el = document.createElement("div");
    el.className = "toast error";
    el.textContent = msg;
    $("toastBox").appendChild(el);
    setTimeout(() => el.remove(), 2800);
  }

  async function api(url, options = {}) {
    const res = await fetch(url, { headers: { "Content-Type": "application/json" }, ...options });
    const text = await res.text();
    let data = null;
    try { data = text ? JSON.parse(text) : null; } catch { data = text; }
    if (!res.ok) throw new Error(data?.error || `HTTP ${res.status}`);
    return data;
  }

  function merge(cur, inc) {
    const all = [...(inc.messages || [])];
    for (const m of cur?.messages || []) if (!all.some((x) => x.id === m.id)) all.push(m);
    all.sort((a, b) => new Date(a.sentAt) - new Date(b.sentAt));
    return { ...inc, messages: all };
  }

  async function loadList() {
    try {
      state.list = await api("/conversations");
      renderList();
      if (!state.sel && state.list.length) {
        await select((state.list.find((c) => c.status !== "Closed") || state.list[0]).id);
      }
    } catch (e) { toast(e.message); }
  }

  function renderList() {
    const box = $("conversationList");
    if (!state.list.length) {
      box.innerHTML = `<div class="empty-note">Chưa có đoạn chat nào.</div>`;
      return;
    }
    const q = ($("msgrSearch").value || "").trim().toLowerCase();
    const items = state.list.filter((c) => {
      if (state.tab === "unread" && !state.unread.has(c.id)) return false;
      if (q && !c.customerName.toLowerCase().includes(q)) return false;
      return true;
    });
    if (!items.length) {
      box.innerHTML = `<div class="empty-note">Không có đoạn chat nào.</div>`;
      return;
    }
    box.innerHTML = items
      .map((c) => {
        const unread = state.unread.has(c.id);
        const online = c.status !== "Closed";
        const preview = c.lastMessagePreview || "Chưa có tin nhắn";
        return `
      <div class="msgr-item ${c.id === state.sel?.id ? "selected" : ""}" data-id="${c.id}">
        <div class="msgr-avatar" style="background:${colorOf(c.customerName)}">${esc(initialOf(c.customerName))}${online ? '<span class="msgr-online"></span>' : ""}</div>
        <div class="msgr-body">
          <div class="msgr-name">${esc(c.customerName)}</div>
          <div class="msgr-preview ${unread ? "unread" : ""}"><span class="msgr-text">${esc(preview)}</span><span class="msgr-time">· ${ago(c.createdAt)}</span></div>
        </div>
        ${unread ? '<span class="msgr-dot"></span>' : ""}
        <button type="button" class="msgr-del" data-del="${c.id}" title="Xóa cuộc trò chuyện">🗑</button>
      </div>`;
      })
      .join("");
    box.querySelectorAll(".msgr-item").forEach((el) => el.addEventListener("click", () => select(el.dataset.id)));
    box.querySelectorAll(".msgr-del").forEach((b) =>
      b.addEventListener("click", (e) => {
        e.stopPropagation();
        removeConversation(b.dataset.del);
      })
    );
  }

  function afterRemoved(id) {
    state.list = state.list.filter((c) => c.id !== id);
    state.unread.delete(id);
    if (state.sel?.id === id) {
      state.sel = null;
      $("agentChatTitle").textContent = "Chưa chọn hội thoại";
      $("agentStatusBadge").textContent = "—";
      $("agentStatusBadge").className = "badge badge-idle";
      $("btnCloseConv").classList.add("hidden");
      $("agentMsgInput").disabled = true;
      $("agentSendBtn").disabled = true;
      $("agentMessages").innerHTML = `<div class="empty-note">Chọn một đoạn chat để bắt đầu trả lời.</div>`;
    }
    renderList();
  }

  async function removeConversation(id) {
    if (!confirm("Xóa cuộc trò chuyện này? Hành động không thể hoàn tác.")) return;
    try {
      const res = await fetch(`/conversations/${id}`, { method: "DELETE" });
      if (!res.ok && res.status !== 404) throw new Error(`HTTP ${res.status}`);
      afterRemoved(id);
    } catch (e) { toast(e.message); }
  }

  async function select(id) {
    try {

      if (state.ok && state.sel && state.sel.id !== id) {
        await state.hub.invoke("LeaveConversationGroup", state.sel.id).catch(() => {});
      }
      state.sel = await api(`/conversations/${id}`);
      state.unread.delete(id);
      if (state.ok) await state.hub.invoke("JoinConversationGroup", id).catch(() => {});
      renderPanel();
      renderList();
      if (state.sel.status !== "Closed") $("agentMsgInput").focus();
    } catch (e) { toast(e.message); }
  }

  function renderPanel() {
    const c = state.sel;
    if (!c) return;
    $("agentChatTitle").textContent = c.participants?.find((p) => p.role === "Customer")?.displayName || "Khách hàng";
    $("agentStatusBadge").textContent = c.status;
    $("agentStatusBadge").className = `badge badge-${c.status}`;
    const closed = c.status === "Closed";
    $("btnCloseConv").classList.toggle("hidden", closed);
    $("agentMsgInput").disabled = closed;
    $("agentSendBtn").disabled = closed;
    $("agentMsgInput").placeholder = closed ? "Phiên đã đóng." : "Nhập phản hồi cho khách hàng...";
    renderMessages();
  }

  function renderMessages() {
    const box = $("agentMessages");
    const msgs = state.sel?.messages || [];
    if (!msgs.length) {
      box.innerHTML = `<div class="empty-note">Chưa có tin nhắn nào.</div>`;
      return;
    }
    box.innerHTML = msgs
      .map((m) => {
        const cls = m.senderRole === "System" ? "system" : (m.senderRole === "Agent" || m.senderRole === "Bot") ? "self" : "other";
        const meta = m.senderRole === "System" ? fmt(m.sentAt) : `${esc(m.senderName)} · ${fmt(m.sentAt)}`;
        return `<div class="a-row ${cls}"><div class="a-meta">${meta}</div><div class="a-bubble">${esc(m.content)}</div></div>`;
      })
      .join("");
    box.scrollTop = box.scrollHeight;
  }

  async function initHub() {
    const conn = new signalR.HubConnectionBuilder().withUrl("/hubs/chat").withAutomaticReconnect().build();
    const dot = (ok) => {
      state.ok = ok;
      $("signalrDot").className = `live-dot ${ok ? "dot-ok" : "dot-warn"}`;
    };

    conn.on("ReceiveMessage", (m) => {
      if (state.sel?.id === m.conversationId && !state.sel.messages.some((x) => x.id === m.id)) {
        state.sel.messages.push(m);
        renderMessages();
      }
      loadList();
    });
    conn.on("ConversationCreated", async (c) => {
      await loadList();
      if (!state.sel || state.sel.status === "Closed") await select(c.id);
    });
    const sync = (d) => {
      if (state.sel?.id === d.id) {
        state.sel = merge(state.sel, d);
        renderPanel();
      }
      loadList();
    };
    conn.on("ConversationJoined", sync);
    conn.on("ConversationClosed", sync);
    conn.on("ConversationUpdated", loadList);
    conn.on("ConversationDeleted", (d) => afterRemoved(d.id));
    conn.on("ConversationActivity", (a) => {
      if (a.senderRole === "Customer" && a.conversationId !== state.sel?.id) state.unread.add(a.conversationId);
      loadList();
    });
    conn.on("UserTyping", ({ conversationId, senderName, senderRole, isTyping }) => {
      if (state.sel?.id !== conversationId || senderRole === "Agent") return;
      $("agentTyping").textContent = isTyping ? `${senderName} đang nhập...` : "";
      $("agentTyping").classList.toggle("hidden", !isTyping);
    });
    conn.onreconnecting(() => dot(false));
    conn.onreconnected(async () => {
      dot(true);
      await conn.invoke("JoinAgentsLobby");
      if (state.sel) await conn.invoke("JoinConversationGroup", state.sel.id).catch(() => {});
    });
    conn.onclose(() => dot(false));

    state.hub = conn;
    try {
      await conn.start();
      dot(true);
      await conn.invoke("JoinAgentsLobby");
    } catch { dot(false); }
  }

  $("agentSendForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const content = $("agentMsgInput").value.trim();
    if (!content || !state.sel || state.sel.status === "Closed") return;
    $("agentMsgInput").value = "";
    const id = state.sel.id;

    try {
      if (state.sel.status === "Waiting") {
        const joined = await api(`/conversations/${id}/join`, {
          method: "POST",
          body: JSON.stringify({ agentName: AGENT, agentId: null })
        });
        state.sel = merge(state.sel, joined);
        renderPanel();
      }
      if (state.ok) {
        await state.hub.invoke("SendMessage", id, "agent-1", AGENT, "Agent", content);
      } else {
        const msg = await api(`/conversations/${id}/messages`, {
          method: "POST",
          body: JSON.stringify({ senderId: "agent-1", senderName: AGENT, senderRole: "Agent", content })
        });
        state.sel.messages.push(msg);
        renderMessages();
      }
      loadList();
    } catch (err) { toast(err.message); }
  });

  $("agentMsgInput").addEventListener("input", () => {
    if (!state.ok || !state.sel || state.sel.status === "Closed") return;
    const id = state.sel.id;
    state.hub.invoke("SendTyping", id, AGENT, "Agent", true).catch(() => {});
    clearTimeout(state.timer);
    state.timer = setTimeout(() => state.hub.invoke("SendTyping", id, AGENT, "Agent", false).catch(() => {}), 1200);
  });

  $("btnCloseConv").addEventListener("click", async () => {
    if (!state.sel || state.sel.status === "Closed") return;
    try {
      const closed = await api(`/conversations/${state.sel.id}/close`, {
        method: "POST",
        body: JSON.stringify({ closedBy: AGENT, resolutionNote: null })
      });
      state.sel = merge(state.sel, closed);
      renderPanel();
      loadList();
    } catch (err) { toast(err.message); }
  });

  initHub().then(loadList);

  $("msgrSearch").addEventListener("input", renderList);
  document.querySelectorAll("#msgrTabs .msgr-tab").forEach((b) =>
    b.addEventListener("click", () => {
      document.querySelectorAll("#msgrTabs .msgr-tab").forEach((x) => x.classList.remove("active"));
      b.classList.add("active");
      state.tab = b.dataset.tab;
      renderList();
    })
  );

  // Bấm vào tiêu đề "Hội thoại" để đóng/mở danh sách, khung chat giữ nguyên
  $("sidebarToggle").addEventListener("click", () => {
    const collapsed = document.querySelector(".sidebar").classList.toggle("list-collapsed");
    $("sidebarArrow").textContent = collapsed ? "▸" : "▾";
  });
})();
