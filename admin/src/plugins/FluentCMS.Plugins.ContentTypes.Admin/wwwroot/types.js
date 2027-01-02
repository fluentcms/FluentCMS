// Hands a text made in the browser to it as a file to save.
export function download(name, text) {
    const url = URL.createObjectURL(new Blob([text], { type: "application/json" }));
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

// Ctrl or Cmd with S opens the plan of the change. In a dialog the key does nothing, saving the page neither.
export function listenForSave(target) {
    const listener = event => {
        if (event.defaultPrevented || event.isComposing || event.altKey || event.shiftKey || !(event.ctrlKey || event.metaKey)
            || typeof event.key !== "string" || (event.key.toLowerCase() !== "s" && event.code !== "KeyS")) {
            return;
        }

        event.preventDefault();
        if (document.querySelector("dialog[open]") === null) {
            target.invokeMethodAsync("RunAsync");
        }
    };

    document.addEventListener("keydown", listener);
    return { dispose: () => document.removeEventListener("keydown", listener) };
}

// A text the browser cannot read, such as "5-" or a date without its year, is the value of an empty input, and the library holds
// back the input event of it. So .NET is told here when such a text comes and goes: at the window, since the library listens at
// the document, and with each key, since Chromium has no event for a part of a date.
const unread = new WeakSet();
Blazor.registerCustomEventType("typesunreadable", { createEventArgs: event => ({ value: event.detail }) });

function tell({ target }) {
    if (!target.closest?.("[data-types-box]") || !target.validity || target.validity.badInput === unread.has(target)) {
        return;
    }

    mark(target);
    target.dispatchEvent(new CustomEvent("typesunreadable", { bubbles: true, detail: String(target.validity.badInput) }));
}

function mark(input) {
    if (input.validity.badInput) {
        unread.add(input);
    } else {
        unread.delete(input);
    }
}

for (const type of ["input", "keyup", "change", "focusout"]) {
    window.addEventListener(type, tell, true);
}

// The input event has told of each text of a number input. At its change the library would write the number anew, rounded or
// as none, over a text that Done refuses.
window.addEventListener("change", event => {
    if (event.target.closest?.("[data-types-box=number]")) {
        event.stopImmediatePropagation();
    }
}, true);

// Those of the inputs that show such a text now.
export function unreadable(ids) {
    const inputs = ids.map(id => document.getElementById(id)).filter(input => input?.validity);
    inputs.forEach(mark);
    return inputs.filter(input => input.validity.badInput).map(input => input.id);
}

// Whether Back leads to the address. Blazor does not know the state of an entry the page was loaded at, as by a reload.
export function isAfter(address) {
    const index = window.navigation?.currentEntry?.index ?? -1;
    return index > 0 && window.navigation.entries()[index - 1].url === address;
}

// Waits for the next frame, as the element may be one that is just drawn. Answers whether it was there.
export async function focus(id) {
    await new Promise(resolve => requestAnimationFrame(resolve));
    const element = document.getElementById(id);
    element?.focus();
    return element !== null;
}
