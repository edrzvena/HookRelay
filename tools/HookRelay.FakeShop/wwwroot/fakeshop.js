(function () {
  'use strict';

  const modeLabel = document.getElementById('mode');
  const modesBox = document.getElementById('modes');
  const duplicates = document.getElementById('duplicates');
  const ordersBody = document.getElementById('orders');

  async function setMode(mode) {
    await fetch('/api/mode/' + encodeURIComponent(mode), { method: 'POST' });
    await refresh();
  }

  function render(state) {
    modeLabel.textContent = state.mode;
    duplicates.textContent = String(state.duplicatesIgnored);

    modesBox.replaceChildren(...state.modes.map(function (name) {
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = name;
      if (name === state.mode) { button.className = 'active'; }
      button.addEventListener('click', function () { setMode(name); });
      return button;
    }));

    ordersBody.replaceChildren(...state.orders.map(function (order) {
      const row = document.createElement('tr');
      [order.eventId, order.type, order.orderId, order.amount, order.receivedAt].forEach(function (value) {
        const cell = document.createElement('td');
        cell.textContent = value;
        row.appendChild(cell);
      });
      return row;
    }));
  }

  async function refresh() {
    try {
      const response = await fetch('/api/state');
      if (response.ok) { render(await response.json()); }
    } catch (e) { /* shop restarting; try again on next tick */ }
  }

  refresh();
  setInterval(refresh, 2000);
})();
