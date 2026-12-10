// The script of the mockup pages. It is no part of the admin, and no screen
// needs it to show: the menus, the drawer and the dialogs open without it.
//
// - the bar at the end of a page: theme, density and direction, kept in
//   localStorage and settable in the address: ?theme=dark&density=compact&dir=rtl
// - an overlay named in the address opens with the page: shell.html#user-menu
// - what the script of the library does for a menu: the state of its button,
//   focus on the first item and the arrow keys
// - the three theme items of the user menu set the theme of the page
// - Ctrl+K opens the command palette, and typing filters its list
// - a page that holds several states of one screen gets a switch in the bar
// - the checkboxes of a list show its selection bar, and a button of a dialog
//   can open the next one
// - a tab shows its panel, and a tab named in the address is the selected one
// - an overlay inside a drawer, or one that names the overlay under it
//   (data-mock-under), opens over it
(() => {
  const root = document.documentElement;
  const options = {
    theme: ['auto', 'light', 'dark'],
    density: ['comfortable', 'compact'],
    dir: ['ltr', 'rtl'],
  };
  const labels = { auto: 'Auto', light: 'Light', dark: 'Dark', comfortable: 'Comfortable', compact: 'Compact', ltr: 'LTR', rtl: 'RTL' };
  const framed = window !== window.top;

  const settings = { theme: 'auto', density: 'comfortable', dir: 'ltr' };
  try {
    Object.assign(settings, JSON.parse(localStorage.getItem('fluentcms-admin-mockups') || '{}'));
  } catch { /* storage may be blocked */ }
  const query = new URLSearchParams(location.search);
  for (const key of Object.keys(options)) {
    if (options[key].includes(query.get(key))) settings[key] = query.get(key);
    if (!options[key].includes(settings[key])) settings[key] = options[key][0];
  }

  function apply() {
    if (settings.theme === 'auto') delete root.dataset.flTheme;
    else root.dataset.flTheme = settings.theme;
    root.dataset.flDensity = settings.density;
    root.dir = settings.dir;
    if (!framed) {
      try {
        localStorage.setItem('fluentcms-admin-mockups', JSON.stringify(settings));
      } catch { /* storage may be blocked */ }
    }
    for (const button of document.querySelectorAll('.mock-switch button[data-key]')) {
      button.setAttribute('aria-pressed', String(settings[button.dataset.key] === button.value));
    }
    for (const item of document.querySelectorAll('[data-mock-theme]')) {
      item.setAttribute('aria-checked', String(item.dataset.mockTheme === settings.theme));
    }
    // A framed mockup takes the settings of the page around it.
    for (const frame of document.querySelectorAll('iframe[data-mock-src]')) {
      const [path, hash = ''] = frame.dataset.mockSrc.split('#');
      const src = `${path}?${new URLSearchParams(settings)}${hash && '#' + hash}`;
      if (frame.getAttribute('src') !== src) frame.setAttribute('src', src);
    }
  }

  function element(tag, attributes = {}, ...children) {
    const e = document.createElement(tag);
    for (const [name, value] of Object.entries(attributes)) e.setAttribute(name, value);
    e.append(...children);
    return e;
  }

  function bar() {
    const all = element('aside', { class: 'mock-bar', 'aria-label': 'Mockup controls' });
    if (!document.body.hasAttribute('data-mock-index')) all.append(element('a', { href: 'index.html' }, 'All mockups'));
    for (const [key, values] of Object.entries(options)) {
      const group = element('div', { class: 'mock-switch', role: 'group', 'aria-label': key });
      for (const value of values) {
        const button = element('button', { type: 'button', value, 'data-key': key }, labels[value]);
        button.addEventListener('click', () => {
          settings[key] = value;
          apply();
        });
        group.append(button);
      }
      all.append(group);
    }
    const states = document.querySelectorAll('.mock-state[data-mock-label]');
    if (states.length) {
      const group = element('div', { class: 'mock-switch', role: 'group', 'aria-label': 'state' });
      for (const state of states) {
        const button = element('button', { type: 'button', 'data-state': state.id }, state.dataset.mockLabel);
        button.addEventListener('click', () => {
          location.hash = state.id;
        });
        group.append(button);
      }
      all.append(group);
    }
    document.body.append(all);
  }

  // The state the address names, or the first one.
  function markState() {
    const buttons = [...document.querySelectorAll('.mock-switch button[data-state]')];
    const named = buttons.find(button => button.dataset.state === location.hash.slice(1));
    for (const button of buttons) button.setAttribute('aria-pressed', String(button === (named || buttons[0])));
  }

  // The selection of a list: one bar for some rows, one for all that match.
  function select(mode) {
    const boxes = [...document.querySelectorAll('.fl-table__select input')];
    if (mode !== 'some') for (const box of boxes) box.checked = mode === 'all';
    const chosen = boxes.filter(box => box.closest('tbody') && box.checked).length;
    for (const bar of document.querySelectorAll('[data-mock-bar]')) {
      bar.hidden = bar.dataset.mockBar !== (mode === 'all' ? 'all' : 'some') || chosen === 0;
    }
    const count = document.querySelector('[data-mock-count]');
    if (count) count.textContent = `${chosen} selected.`;
    mixed();
  }

  // The checkbox of a table's header: checked with every row of the page,
  // and the library's mixed state, a dash, with some of them.
  function mixed() {
    for (const page of document.querySelectorAll('thead .fl-table__select input')) {
      const rows = [...page.closest('table').querySelectorAll('tbody .fl-table__select input')];
      const chosen = rows.filter(row => row.checked).length;
      page.checked = rows.length > 0 && chosen === rows.length;
      page.indeterminate = chosen > 0 && chosen < rows.length;
    }
  }

  // A part that only the address #name shows (data-mock-at="name"), and one it hides (data-mock-not-at).
  function parts() {
    const name = location.hash.slice(1);
    for (const part of document.querySelectorAll('[data-mock-at]')) part.toggleAttribute('data-mock-off', part.dataset.mockAt !== name);
    for (const part of document.querySelectorAll('[data-mock-not-at]')) part.toggleAttribute('data-mock-off', part.dataset.mockNotAt === name);
  }

  // A tab and its panel, as the script of the library selects them.
  function selectTab(tab) {
    for (const other of tab.closest('[role="tablist"]').querySelectorAll('[role="tab"]')) {
      const selected = other === tab;
      other.setAttribute('aria-selected', String(selected));
      other.tabIndex = selected ? 0 : -1;
      const panel = document.getElementById(other.getAttribute('aria-controls'));
      if (panel) panel.hidden = !selected;
    }
  }

  // The overlay the address names, opened as its own button would open it.
  function openNamed() {
    const target = location.hash && document.getElementById(location.hash.slice(1));
    if (!target) return;
    if (target.matches('[role="tab"]')) selectTab(target);
    // An overlay that opens from another one shows over it: a part of a drawer,
    // or a dialog that names the overlay under it. A part of a tab shows its tab.
    const under = target.dataset.mockUnder ? document.getElementById(target.dataset.mockUnder) : target.parentElement.closest('dialog');
    if (under && !under.open) under.showModal();
    const panel = target.closest('[role="tabpanel"][hidden]');
    if (panel) selectTab(document.getElementById(panel.getAttribute('aria-labelledby')));
    if (target.hasAttribute('data-mock-select-all')) select('all');
    if (target.matches('dialog')) {
      if (!target.open) target.showModal();
    } else if (target.matches('[popover]')) {
      // The button that opens it; a state of a popover that no button opens names its button.
      const source = [...document.querySelectorAll(`[popovertarget="${target.id}"]`)].find(el => !target.contains(el))
        || document.getElementById(target.dataset.mockSource || '');
      if (source) source.scrollIntoView({ block: 'center' });
      try {
        target.showPopover({ source });
      } catch {
        target.showPopover();
      }
    }
  }

  // ---- What the script of the library does ----

  let invoker = null;

  document.addEventListener('click', event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    invoker = target.closest('[popovertarget]') || invoker;

    const tab = target.closest('[role="tab"]');
    if (tab) selectTab(tab);
    const choice = target.closest('[data-mock-select]');
    if (choice) select(choice.dataset.mockSelect);
    const next = target.closest('[data-mock-next]');
    if (next) document.getElementById(next.dataset.mockNext).showModal();

    // An item of a menu: a choice is marked, an action closes the menu.
    const item = target.closest('.fl-menu[popover] .fl-menu__item');
    const role = item && item.getAttribute('role');
    if (role === 'menuitemradio') {
      for (const other of item.parentElement.querySelectorAll('[role="menuitemradio"]')) other.setAttribute('aria-checked', String(other === item));
      if (item.dataset.mockTheme) {
        settings.theme = item.dataset.mockTheme;
        apply();
      }
    } else if (item) {
      item.closest('.fl-menu').hidePopover();
    }
  }, true);

  document.addEventListener('toggle', event => {
    const popover = event.target;
    if (!(popover instanceof HTMLElement) || !popover.matches('.fl-menu[popover], .fl-popover[popover]')) return;
    const open = event.newState === 'open';
    const buttons = document.querySelectorAll(`[popovertarget="${popover.id}"]`);
    for (const button of buttons) button.setAttribute('aria-expanded', String(open && (button === invoker || buttons.length === 1)));
    if (open && popover.matches('.fl-menu')) popover.querySelector('.fl-menu__item').focus({ focusVisible: false });
  }, true);

  document.addEventListener('change', event => {
    const box = event.target instanceof Element && event.target.closest('.fl-table__select input');
    if (!box || !document.querySelector('[data-mock-bar]')) return;
    const rows = [...document.querySelectorAll('tbody .fl-table__select input')];
    const page = document.querySelector('thead .fl-table__select input');
    if (box === page) for (const row of rows) row.checked = page.checked;
    select('some');
  });

  document.addEventListener('keydown', event => {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
      const palette = document.querySelector('.fl-command-palette');
      if (!palette) return;
      event.preventDefault();
      if (palette.open) palette.close();
      else palette.showModal();
      return;
    }
    const tab = event.target instanceof Element && event.target.closest('[role="tab"]');
    if (tab && (event.key === 'ArrowRight' || event.key === 'ArrowLeft')) {
      const tabs = [...tab.closest('[role="tablist"]').querySelectorAll('[role="tab"]')];
      const next = tabs[(tabs.indexOf(tab) + (event.key === 'ArrowRight' ? 1 : -1) + tabs.length) % tabs.length];
      selectTab(next);
      next.focus();
      return;
    }
    const menu = event.target instanceof Element && event.target.closest('.fl-menu[popover]');
    if (!menu) return;
    const items = [...menu.querySelectorAll('.fl-menu__item')];
    const at = items.indexOf(document.activeElement);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: items.length - 1 }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    items[(to + items.length) % items.length].focus();
  });

  // The command palette: the typed text filters the list, the arrow keys move
  // the active result, and Enter follows it.
  function palette(dialog) {
    const input = dialog.querySelector('.fl-command-palette__input');
    const list = dialog.querySelector('.fl-command-palette__list');
    const empty = dialog.querySelector('.fl-command-palette__empty');
    const all = [...dialog.querySelectorAll('.fl-command-palette__option')];
    const shown = () => all.filter(option => !option.hidden);

    function activate(option) {
      for (const each of all) each.setAttribute('aria-selected', String(each === option));
      if (option) {
        input.setAttribute('aria-activedescendant', option.id);
        option.scrollIntoView({ block: 'nearest' });
      } else {
        input.removeAttribute('aria-activedescendant');
      }
    }

    input.addEventListener('input', () => {
      const text = input.value.trim().toLowerCase();
      for (const option of all) option.hidden = !option.textContent.toLowerCase().includes(text);
      for (const group of dialog.querySelectorAll('.fl-command-palette__group')) group.hidden = !group.querySelector('.fl-command-palette__option:not([hidden])');
      const some = shown().length > 0;
      list.hidden = !some;
      empty.hidden = some;
      if (!some) empty.querySelector('strong').textContent = `Nothing matches “${input.value.trim()}”`;
      input.setAttribute('aria-expanded', String(some));
      activate(shown()[0] || null);
    });

    input.addEventListener('keydown', event => {
      const options = shown();
      const at = options.findIndex(option => option.getAttribute('aria-selected') === 'true');
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        if (options.length) activate(options[(at + (event.key === 'ArrowDown' ? 1 : -1) + options.length) % options.length]);
      } else if (event.key === 'Enter' && at >= 0) {
        event.preventDefault();
        options[at].click();
      }
    });
  }

  // Start. The settings go on <html> before the first paint.

  apply();

  document.addEventListener('DOMContentLoaded', () => {
    if (!framed) bar();
    apply();
    for (const dialog of document.querySelectorAll('.fl-command-palette')) palette(dialog);
    const drawer = document.querySelector('.fl-app-shell__drawer');
    if (drawer) {
      matchMedia('(min-width: 48rem)').addEventListener('change', event => {
        if (event.matches && drawer.open) drawer.close();
      });
    }
    openNamed();
    markState();
    mixed();
    parts();
    addEventListener('hashchange', () => {
      openNamed();
      markState();
      parts();
    });
  });
})();
