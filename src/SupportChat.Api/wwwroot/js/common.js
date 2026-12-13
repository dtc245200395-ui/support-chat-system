window.SupportChatUi = (() => {
  function escapeHtml(text) {
    const div = document.createElement('div');
    div.textContent = text ?? '';
    return div.innerHTML;
  }

  function formatTime(iso) {
    if (!iso) return '—';
    return new Date(iso).toLocaleString('vi-VN');
  }

  function formatShortTime(iso) {
    if (!iso) return '';
    return new Date(iso).toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  }

  function statusBadge(status) {
    const normalized = (status || '').toLowerCase();
    const cls = normalized === 'active'
      ? 'badge-active'
      : normalized === 'closed'
        ? 'badge-closed'
        : 'badge-waiting';
    return `<span class="badge ${cls}">${escapeHtml(status)}</span>`;
  }

  async function apiRequest(url, options = {}) {
    const response = await fetch(url, {
      headers: { 'Content-Type': 'application/json', ...(options.headers || {}) },
      ...options
    });
    const text = await response.text();
    const data = text ? JSON.parse(text) : null;
    if (!response.ok) {
      throw new Error(data?.error || data?.title || `HTTP ${response.status}`);
    }
    return data;
  }

  function buildHubConnection() {
    if (!window.signalR) {
      throw new Error('Không thể tải thư viện SignalR Client.');
    }
    return new signalR.HubConnectionBuilder()
      .withUrl('/hubs/chat')
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.Information)
      .build();
  }

  return {
    escapeHtml,
    formatTime,
    formatShortTime,
    statusBadge,
    apiRequest,
    buildHubConnection
  };
})();
