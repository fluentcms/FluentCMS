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

// Waits for the next frame, as the element may be one that is just drawn. Answers whether it was there.
export async function focus(id) {
    await new Promise(resolve => requestAnimationFrame(resolve));
    const element = document.getElementById(id);
    element?.focus();
    return element !== null;
}
