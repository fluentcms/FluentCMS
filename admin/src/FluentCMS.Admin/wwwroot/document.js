// The admin's interop with the document: its language and direction, its theme, the branding's accent as a custom
// property and its favicon, the return of focus to a dialog's opener, the close of a dialog, focus inside a dialog, focus on an element by its id, focus on a panel beside a form, focus on the page's heading, the question
// before a tab with unsaved forms closes, the moment the tab is hidden, the keyboard shortcuts of a form, a text put on the clipboard, and the drag of an
// item that orders by drag.

// Firefox starts a drag only when its data is set, which Blazor's drag events cannot do; the item's order is the page's.
document.addEventListener("dragstart", event => {
    if (event.target instanceof Element && event.target.closest("[data-drag-item]") && event.dataTransfer?.types.length === 0) {
        event.dataTransfer.setData("text/plain", "");
    }
});

export function setLanguage(lang, dir) {
    document.documentElement.lang = lang;
    document.documentElement.dir = dir;
}

export function setTheme(theme) {
    if (theme) {
        document.documentElement.dataset.flTheme = theme;
    } else {
        delete document.documentElement.dataset.flTheme;
    }
}

export function setProperty(name, value) {
    document.documentElement.style.setProperty(name, value);
}

// The branding's favicon in the place of the built-in one, which index.html links: beside it, it would win by its order only.
export function setIcon(href) {
    const [link, ...others] = document.querySelectorAll("link[rel~='icon']");
    const icon = link ?? document.head.appendChild(Object.assign(document.createElement("link"), { rel: "icon" }));
    icon.removeAttribute("type");
    icon.setAttribute("href", href);
    others.forEach(other => other.remove());
}

export function isApplePlatform() {
    const platform = navigator.userAgentData?.platform || navigator.platform || "";
    return /mac|iphone|ipad|ipod/i.test(platform);
}

// Wrapped, since no element may have focus.
export function rememberFocus() {
    return { element: document.activeElement };
}

export function returnFocus(opener) {
    const element = opener.element;
    if (element instanceof HTMLElement && element.isConnected) {
        element.focus();
    }
}

// Closed as the library closes the shell's drawer on a followed link, which gives focus back as it does then. From the
// breakpoint the drawer is the sidebar, a dialog that is not open, so nothing changes.
export function closeDialog(id) {
    const dialog = document.getElementById(id);
    if (dialog instanceof HTMLDialogElement && dialog.open) {
        dialog.close();
    }
}

export function focusElement(id) {
    document.getElementById(id)?.focus();
}

// The panel is a plugin's own markup, so nothing in it need take focus: its title, or else its first element, is made to.
export function focusPanel(id) {
    const panel = document.getElementById(id);
    const target = panel?.querySelector("h1, h2, h3, h4, h5, h6") ?? panel?.firstElementChild;
    if (target instanceof HTMLElement) {
        if (target.tabIndex < 0) {
            target.tabIndex = -1;
        }

        target.focus();
    }
}

// A delay lets a timer that gives focus back to a dialog's opener run first; timers of the page run in the order they expire.
export function focusHeading(delay) {
    setTimeout(() => focusShownHeading(document.activeElement, Date.now() + 2000), delay);
}

// A page may draw its heading only once it has read what it needs, as a list after an entry's form does, so the heading is
// waited for, frame by frame, for two seconds at most, and taken only while focus is still where the route change left it.
function focusShownHeading(left, until) {
    // Focus on the body is focus lost with an element the page removed, not a place the user chose.
    if (document.activeElement !== left && document.activeElement !== document.body) {
        return;
    }

    const heading = document.querySelector("main h1");
    if (heading instanceof HTMLElement) {
        heading.focus();
    } else if (Date.now() < until) {
        requestAnimationFrame(() => focusShownHeading(left, until));
    }
}

// An element of an open dialog, unless focus is inside the dialog already, as where it was lost with an element the dialog
// removed.
export function focusInDialog(dialogId, elementId) {
    const dialog = document.getElementById(dialogId);
    const element = document.getElementById(elementId);
    if (dialog instanceof HTMLDialogElement && dialog.open && element instanceof HTMLElement && !dialog.contains(document.activeElement)) {
        element.focus();
    }
}

// The browser asks before the tab closes or reloads while a form has unsaved changes; the admin's own redirects turn it off
// first, once the forms are kept or given up.
let unloadGuarded = false;
let unloadPassed = false;

function askBeforeUnload(event) {
    if (unloadPassed) {
        unloadPassed = false;
        return;
    }

    event.preventDefault();
    event.returnValue = "";
}

export function guardUnload(on) {
    if (on === unloadGuarded) {
        return;
    }

    unloadGuarded = on;
    if (on) {
        window.addEventListener("beforeunload", askBeforeUnload);
    } else {
        window.removeEventListener("beforeunload", askBeforeUnload);
    }
}

// The next unload is not asked about, once. The browser raises it before it requests the address, so a download uses it up
// too; the limit is for a navigation that another handler prevented.
export function passUnload() {
    unloadPassed = true;
    setTimeout(() => unloadPassed = false, 1000);
}

// The browser refuses a write it does not allow, as outside a secure context or without the page's focus.
export async function copyText(text) {
    try {
        await navigator.clipboard.writeText(text);
        return true;
    } catch {
        return false;
    }
}

function isTextEntry(element) {
    return element instanceof HTMLElement
        && (element.isContentEditable || element.closest("input, textarea, select, [contenteditable='true'], [role='textbox']") !== null);
}

function isDialog(node) {
    return node instanceof HTMLDialogElement || (node instanceof HTMLElement && node.localName === "fluent-dialog");
}

// A modal dialog keeps focus inside it, so a key pressed while one is open comes from it; the library's dialog holds a
// native one in its shadow root, which is open while it shows.
function inOpenDialog(event) {
    return event.composedPath().some(isDialog)
        || document.querySelector("dialog[open]") !== null
        || [...document.querySelectorAll("fluent-dialog")].some(host => host.shadowRoot?.querySelector("dialog[open]"));
}

// The letter of a shortcut by its key, or by its place on the keyboard for a layout whose key gives another letter.
function isLetter(event, letter) {
    return event.key.toLowerCase() === letter || event.code === `Key${letter.toUpperCase()}`;
}

// The shortcuts of a form (spec 4.5): Ctrl or Cmd with S saves and with Shift and Enter publishes, and ? lists them where it
// types no character. A key the page handled already, and any key while a dialog is open, are left alone.
export function listenForShortcuts(target) {
    const listener = event => {
        if (event.defaultPrevented || event.isComposing || event.altKey || typeof event.key !== "string") {
            return;
        }

        const command = event.ctrlKey || event.metaKey
            ? (!event.shiftKey && isLetter(event, "s") ? "save" : event.shiftKey && event.key === "Enter" ? "publish" : null)
            : event.key === "?" && !isTextEntry(event.composedPath()[0] ?? event.target) ? "help" : null;
        if (command === null) {
            return;
        }

        // Saving the page is not what Ctrl+S means here, in a dialog either.
        if (inOpenDialog(event)) {
            if (command === "save") {
                event.preventDefault();
            }

            return;
        }

        event.preventDefault();
        target.invokeMethodAsync("RunAsync", command);
    };

    document.addEventListener("keydown", listener);
    return {
        dispose: () => document.removeEventListener("keydown", listener),
    };
}

// Hidden is the last a page is told for certain before the browser may discard it, on a phone above all.
export function listenForHidden(target) {
    const listener = () => {
        if (document.visibilityState === "hidden") {
            target.invokeMethodAsync("RunAsync");
        }
    };

    document.addEventListener("visibilitychange", listener);
    return {
        dispose: () => document.removeEventListener("visibilitychange", listener),
    };
}
