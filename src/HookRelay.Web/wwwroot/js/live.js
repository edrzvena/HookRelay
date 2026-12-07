// Live updates and small helpers. External file only: the CSP forbids inline scripts and handlers.
(function () {
  'use strict';

  var container = document.querySelector('[data-live]');

  function openDetailIds() {
    return Array.prototype.map.call(container.querySelectorAll('details[open]'), function (d) { return d.id; });
  }

  async function refresh() {
    if (document.hidden || !container) return;
    var url = new URL(location.href);
    url.searchParams.set('partial', '1');
    try {
      var response = await fetch(url, { credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } });
      if (!response.ok) return;
      var html = await response.text();
      var open = openDetailIds();
      container.innerHTML = html;
      stopIfTerminal();
      open.forEach(function (id) {
        var el = id && document.getElementById(id);
        if (el) el.open = true;
      });
      tick();
    } catch (e) {
      // Network blip: the next poll retries.
    }
  }

  function format(seconds) {
    if (seconds <= 0) return 'now';
    if (seconds < 60) return seconds + 's';
    var m = Math.floor(seconds / 60);
    if (seconds < 3600) return m + 'm ' + (seconds % 60) + 's';
    return Math.floor(m / 60) + 'h ' + (m % 60) + 'm';
  }

  function tick() {
    document.querySelectorAll('[data-next-attempt]').forEach(function (el) {
      var at = Date.parse(el.getAttribute('data-next-attempt'));
      if (isNaN(at)) return;
      el.textContent = format(Math.ceil((at - Date.now()) / 1000));
    });
  }

  document.addEventListener('click', function (event) {
    var button = event.target.closest('[data-copy]');
    if (!button || !navigator.clipboard) return;
    navigator.clipboard.writeText(button.getAttribute('data-copy')).then(function () {
      var label = button.textContent;
      button.textContent = 'Copied';
      setTimeout(function () { button.textContent = label; }, 1500);
    });
  });

  document.addEventListener('submit', function (event) {
    var message = event.target.getAttribute && event.target.getAttribute('data-confirm');
    if (message && !window.confirm(message)) event.preventDefault();
  });

  // The fragment marks itself terminal (Delivered or Failed): nothing left to watch.
  var timer = null;
  function stopIfTerminal() {
    if (timer !== null && container.querySelector('[data-live-terminal="true"]')) {
      clearInterval(timer);
      timer = null;
    }
  }

  if (container && !container.querySelector('[data-live-terminal="true"]')) timer = setInterval(refresh, 2000);
  setInterval(tick, 1000);
  tick();
})();
