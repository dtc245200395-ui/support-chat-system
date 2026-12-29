(() => {
  const KEY = "supportchat_customer_conversation";
  const NAME_KEY = "supportchat_customer_name";
  const state = { hub: null, ok: false, conv: null, creating: false, timer: null };
  const $ = (id) => document.getElementById(id);

  const esc = (s) => String(s ?? "").replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");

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

  function customerName() {
    let n = localStorage.getItem(NAME_KEY);
    if (!n) {
      n = `Khách #${Math.floor(1000 + Math.random() * 9000)}`;
      localStorage.setItem(NAME_KEY, n);
    }
    return n;
  }

  function merge(cur, inc) {
    const all = [...(inc.messages || [])];
    for (const m of cur?.messages || []) if (!all.some((x) => x.id === m.id)) all.push(m);
    all.sort((a, b) => new Date(a.sentAt) - new Date(b.sentAt));
    return { ...inc, messages: all };
  }

  function renderHeader() {
    const c = state.conv;
    const agent = c?.participants?.find((p) => p.role === "Agent");
    $("widgetStatus").textContent = !c
      ? "Sẵn sàng hỗ trợ"
      : c.status === "Closed"
      ? "Phiên đã đóng — nhắn tin để mở phiên mới"
      : agent
      ? `Đang chat với ${agent.displayName}`
      : "Đang chờ nhân viên...";
  }

  function renderMessages() {
    const box = $("custMessages");
    const msgs = state.conv?.messages || [];
    if (!msgs.length) {
      box.innerHTML = `<div class="w-row w-bot"><div class="w-avatar">🤖</div><div class="w-bubble">Xin chào! Bạn cần hỗ trợ gì? Nhắn tin ngay bên dưới nhé.</div></div>`;
      return;
    }
    box.innerHTML = msgs
      .map((m) =>
        m.senderRole === "System"
          ? `<div class="w-row w-system"><div class="w-bubble">${esc(m.content)}</div></div>`
          : m.senderRole === "Customer"
          ? `<div class="w-row w-user"><div class="w-bubble">${esc(m.content)}</div></div>`
          : `<div class="w-row w-bot"><div class="w-avatar">🤖</div><div class="w-bubble">${esc(m.content)}</div></div>`
      )
      .join("");
    box.scrollTop = box.scrollHeight;
  }

  async function joinGroup(id) {
    if (state.ok) await state.hub.invoke("JoinConversationGroup", id).catch(() => {});
  }

  async function initHub() {
    const conn = new signalR.HubConnectionBuilder().withUrl("/hubs/chat").withAutomaticReconnect().build();

    conn.on("ReceiveMessage", (m) => {
      if (state.conv?.id !== m.conversationId) return;
      if (!state.conv.messages.some((x) => x.id === m.id)) state.conv.messages.push(m);
      renderMessages();
    });
    const sync = (d) => {
      if (state.conv?.id !== d.id) return;
      state.conv = merge(state.conv, d);
      if (d.status === "Closed") localStorage.removeItem(KEY);
      renderHeader();
      renderMessages();
    };
    conn.on("ConversationJoined", sync);
    conn.on("ConversationClosed", sync);
    conn.on("ConversationDeleted", (d) => {
      if (state.conv?.id !== d.id) return;
      state.conv = null;
      localStorage.removeItem(KEY);
      renderHeader();
      renderMessages();
    });
    conn.on("UserTyping", ({ conversationId, senderName, senderRole, isTyping }) => {
      if (state.conv?.id !== conversationId || senderRole === "Customer") return;
      $("custTyping").textContent = isTyping ? `${senderName} đang nhập...` : "";
      $("custTyping").classList.toggle("hidden", !isTyping);
    });
    conn.onreconnected(() => state.conv && joinGroup(state.conv.id));

    state.hub = conn;
    try { await conn.start(); state.ok = true; } catch { state.ok = false; }
  }

  $("btnNewChat").addEventListener("click", () => {
    state.conv = null;
    localStorage.removeItem(KEY);
    renderHeader();
    renderMessages();
    $("custMsgInput").focus();
  });

  $("custSendForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const content = $("custMsgInput").value.trim();
    if (!content || state.creating) return;
    $("custMsgInput").value = "";

    try {
      if (!state.conv || state.conv.status === "Closed") {
        state.creating = true;
        const created = await api("/conversations", {
          method: "POST",
          body: JSON.stringify({
            customerName: customerName(),
            customerEmail: null,
            subject: content.length > 45 ? content.slice(0, 42) + "..." : content,
            initialMessage: content
          })
        });
        state.conv = created;
        localStorage.setItem(KEY, created.id);
        await joinGroup(created.id);
        renderHeader();
        renderMessages();
        return;
      }

      const cust = state.conv.participants.find((p) => p.role === "Customer");
      if (state.ok) {
        await state.hub.invoke("SendMessage", state.conv.id, cust.externalId, cust.displayName, "Customer", content);
      } else {
        const msg = await api(`/conversations/${state.conv.id}/messages`, {
          method: "POST",
          body: JSON.stringify({ senderId: cust.externalId, senderName: cust.displayName, senderRole: "Customer", content })
        });
        state.conv.messages.push(msg);
        renderMessages();
      }
    } catch (err) {
      toast(err.message);
    } finally {
      state.creating = false;
    }
  });

  document.querySelectorAll(".suggest-chip").forEach((chip) =>
    chip.addEventListener("click", () => {
      $("custMsgInput").value = chip.textContent.trim();
      $("custSendForm").requestSubmit();
    })
  );

  $("custMsgInput").addEventListener("input", () => {
    if (!state.ok || !state.conv || state.conv.status === "Closed") return;
    const id = state.conv.id, n = customerName();
    state.hub.invoke("SendTyping", id, n, "Customer", true).catch(() => {});
    clearTimeout(state.timer);
    state.timer = setTimeout(() => state.hub.invoke("SendTyping", id, n, "Customer", false).catch(() => {}), 1200);
  });

  (async () => {
    renderMessages();
    await initHub();
    const id = localStorage.getItem(KEY);
    if (!id) return;
    try {
      const d = await api(`/conversations/${id}`);
      if (d.status === "Closed") return localStorage.removeItem(KEY);
      state.conv = d;
      await joinGroup(d.id);
      renderHeader();
      renderMessages();
    } catch {
      localStorage.removeItem(KEY);
    }
  })();
})();
