// The rich text editor of the admin (spec 4.7): Tiptap on the server's rich text model, driven by RichTextFieldEditor. The
// document goes to Blazor as JSON, debounced, and Blazor holds the form's value; the toolbar is Blazor's markup, whose
// roving focus this module keeps. No access token or request goes through here.
import { Editor, getSchema } from "@tiptap/core";
import { UndoRedo } from "@tiptap/extensions";
import { Slice } from "@tiptap/pm/model";
import { NodeSelection } from "@tiptap/pm/state";
import * as edits from "./edit.js";
import {
    ENTRY_LINK, INLINE_BLOCK, MEDIA, blockIds, entryTitles, extensions, fits, fromEditor, isEmpty, isInlineBlock, isMedia, isSafeHref, pathOf,
    randomId, references, toEditor, withFreshIds,
} from "./schema.js";

const DELAY = 250;

const COMMANDS = {
    bold: (chain) => chain.toggleBold(),
    italic: (chain) => chain.toggleItalic(),
    underline: (chain) => chain.toggleUnderline(),
    strike: (chain) => chain.toggleStrike(),
    code: (chain) => chain.toggleCode(),
    paragraph: (chain) => chain.setParagraph(),
    heading1: (chain) => chain.toggleHeading({ level: 1 }),
    heading2: (chain) => chain.toggleHeading({ level: 2 }),
    heading3: (chain) => chain.toggleHeading({ level: 3 }),
    bulletList: (chain) => chain.toggleBulletList(),
    orderedList: (chain) => chain.toggleOrderedList(),
    blockquote: (chain) => chain.toggleBlockquote(),
    codeBlock: (chain) => chain.toggleCodeBlock(),
    horizontalRule: (chain) => chain.setHorizontalRule(),
    undo: (chain) => chain.undo(),
    redo: (chain) => chain.redo(),
};

const STATES = [
    ["bold", (editor) => editor.isActive("bold")],
    ["italic", (editor) => editor.isActive("italic")],
    ["underline", (editor) => editor.isActive("underline")],
    ["strike", (editor) => editor.isActive("strike")],
    ["code", (editor) => editor.isActive("code")],
    ["paragraph", (editor) => editor.isActive("paragraph")],
    ["heading1", (editor) => editor.isActive("heading", { level: 1 })],
    ["heading2", (editor) => editor.isActive("heading", { level: 2 })],
    ["heading3", (editor) => editor.isActive("heading", { level: 3 })],
    ["bulletList", (editor) => editor.isActive("bulletList")],
    ["orderedList", (editor) => editor.isActive("orderedList")],
    ["blockquote", (editor) => editor.isActive("blockquote")],
    ["codeBlock", (editor) => editor.isActive("codeBlock")],
    ["link", (editor) => editor.isActive("link")],
    ["entryLink", (editor) => editor.isActive(ENTRY_LINK)],
];

// The actions Blazor opens a picker or a form for, by Mod+Alt and a key, as the toolbar names them.
const ACTIONS = { KeyK: "entryLink", KeyM: "media", KeyB: "inlineBlock" };

// The document of a value, or undefined for one that is not JSON; null is an empty field.
function parse(json) {
    if (!json) {
        return null;
    }

    try {
        return JSON.parse(json);
    } catch {
        return undefined;
    }
}

function fitting(schema, json) {
    const document = parse(json);
    return document === null || (document !== undefined && fits(schema, document));
}

// The value Blazor holds: the document as the server's model, or null for an empty one, so that a required field is empty.
function valueOf(editor) {
    const document = fromEditor(editor.getJSON());
    return isEmpty(document) ? null : JSON.stringify(document);
}

function isMod(event) {
    return event.ctrlKey || event.metaKey;
}

// The toolbar's buttons take focus one at a time: the arrows move between them, Home and End to the ends, Escape back to the
// text, and Alt+F10 in the text to the toolbar.
function rovingFocus(toolbar, editor) {
    let current = 0;
    // The toolbar's own buttons, not the items of the menu of text styles inside it, which keep the keys of a menu.
    const buttons = () => [...toolbar.querySelectorAll(":scope > button")];
    const mark = () => buttons().forEach((button, index) => button.setAttribute("tabindex", index === current ? "0" : "-1"));
    const move = (index) => {
        const all = buttons();
        if (all.length === 0) {
            return;
        }

        current = (index + all.length) % all.length;
        mark();
        all[current].focus();
    };

    const onKeyDown = (event) => {
        const all = buttons();
        const index = all.indexOf(event.target);
        if (index < 0) {
            return;
        }

        const rtl = getComputedStyle(toolbar).direction === "rtl";
        const next = rtl ? "ArrowLeft" : "ArrowRight";
        const previous = rtl ? "ArrowRight" : "ArrowLeft";
        if (event.key === next) {
            move(index + 1);
        } else if (event.key === previous) {
            move(index - 1);
        } else if (event.key === "Home") {
            move(0);
        } else if (event.key === "End") {
            move(all.length - 1);
        } else if (event.key === "Escape") {
            editor.commands.focus();
        } else {
            return;
        }

        event.preventDefault();
    };

    const onFocusIn = (event) => {
        const index = buttons().indexOf(event.target);
        if (index >= 0 && index !== current) {
            current = index;
            mark();
        }
    };

    toolbar.addEventListener("keydown", onKeyDown);
    toolbar.addEventListener("focusin", onFocusIn);
    mark();

    return {
        focus: () => move(current),
        refresh: mark,
        dispose: () => {
            toolbar.removeEventListener("keydown", onKeyDown);
            toolbar.removeEventListener("focusin", onFocusIn);
        },
    };
}

// Whether the editor runs on a Mac, where Tiptap's Mod is Command rather than Control.
export function isMac() {
    return /Mac|iPhone|iPad/.test(navigator.userAgentData?.platform ?? navigator.platform ?? "");
}

// What the node views and the entry titles show, which Blazor reads and sets: a media asset's preview by its id, an entry's
// title by its type and id, a block type's name, and the drawings of the icons a node row shows. `open` and `editable` are
// the editor's, once it exists: the button of a row opens the node's dialog, and a read-only editor has no button.
function createViews(options) {
    const media = new Map();
    const titles = new Map();
    const shown = new Set();
    return {
        labels: options.labels,
        icons: options.icons ?? {},
        media: (id) => media.get(id),
        entryTitle: (id, type) => titles.get(`${type}/${id}`) ?? options.labels.entryLink,
        blockLabel: (type) => options.blockLabels?.[type],
        editable: () => false,
        open: () => {},
        attach: (view) => shown.add(view),
        detach: (view) => shown.delete(view),
        setMedia: (id, info) => {
            media.set(id, info);
            shown.forEach((view) => view.id() === id && view.render());
        },
        setTitle: (type, id, title) => titles.set(`${type}/${id}`, title),
        renderAll: () => shown.forEach((view) => view.render()),
        clear: () => shown.clear(),
    };
}

// Creates the editor on `element`, which becomes the editable text itself, with the toolbar `toolbar` (null when
// read-only), and calls back `host` with
// OnChangeAsync(json), OnStateAsync(states), OnLinkRequestedAsync(), OnCommandRequestedAsync(action) for a shortcut of an
// entry link, media or an inline block, OnKeptRequestedAsync() for Enter on a selected media or inline block, and
// OnReferencesAsync(media, entries) when the document's references change. It answers null, and creates nothing, for a value
// the editor cannot hold whole, which the component shows read-only instead.
export async function create(element, toolbar, host, json, options) {
    const origin = randomId();
    const schema = getSchema(extensions(options.labels, origin));
    if (!fitting(schema, json)) {
        return null;
    }

    let editor = null;
    let timer = null;
    // Whether a transaction changed the document since the value was last sent; nothing else is sent, so focus and blur on a
    // document the editor normalised, such as its order of marks, are no change.
    let pending = false;
    let state = "";

    // A call after Blazor let the component go has no one to answer it.
    const call = (method, ...args) => host.invokeMethodAsync(method, ...args).catch(() => {});

    const take = () => {
        clearTimeout(timer);
        timer = null;
        const changed = pending;
        pending = false;
        return { changed, value: changed ? valueOf(editor) : null };
    };

    const send = () => {
        const { changed, value } = take();
        if (changed) {
            call("OnChangeAsync", value);
        }
    };

    // The first change of a burst goes at once, so the form knows it has unsaved changes; the rest follow once typing pauses.
    const onUpdate = () => {
        const first = timer === null;
        pending = true;
        if (first) {
            send();
        } else {
            clearTimeout(timer);
        }

        timer = setTimeout(send, DELAY);
    };

    const report = (target) => {
        const active = STATES.filter(([, isActive]) => isActive(target)).map(([name]) => name);
        const next = active.join(" ");
        if (next !== state) {
            state = next;
            call("OnStateAsync", active);
        }
    };

    // The element keeps the class Blazor gave it; ProseMirror adds its own beside it.
    const attributes = {
        id: options.textboxId,
        role: "textbox",
        "aria-multiline": "true",
        "aria-labelledby": options.labelledBy,
        spellcheck: "true",
    };

    const views = createViews(options);
    views.editable = () => (editor ? editor.isEditable : options.editable);
    // The button of a media or block row selects its node and opens its dialog, as Enter on the selected node does.
    views.open = (position) => {
        if (typeof position !== "number" || !editor?.isEditable) {
            return;
        }

        editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, position)));
        call("OnKeptRequestedAsync");
    };
    let referred = "";
    const refer = () => {
        const found = references(editor.state.doc);
        const next = JSON.stringify(found);
        if (next !== referred) {
            referred = next;
            call("OnReferencesAsync", found.media, found.entries);
        }
    };

    // The media or inline block the selection is on, which Enter opens.
    const selectedKept = () => edits.selectedKept(editor.state);

    const initial = parse(json);
    // Tiptap's own styles are the few rules ProseMirror needs, such as the spaces kept in the text; the look is the admin's.
    editor = new Editor({
        element: { mount: element },
        injectCSS: true,
        enableContentCheck: true,
        editable: options.editable,
        content: initial ? toEditor(initial) : null,
        extensions: [...extensions(options.labels, origin, views), UndoRedo],
        editorProps: {
            attributes,
            handleKeyDown: (_, event) => {
                if (event.key === "Enter" && !event.shiftKey && !event.altKey && !isMod(event) && editor.isEditable && selectedKept()) {
                    call("OnKeptRequestedAsync");
                    return true;
                }

                return false;
            },
            handleDoubleClickOn: (view, position, node, nodePosition, event, direct) => {
                if (!direct || !editor.isEditable || !(isMedia(node) || isInlineBlock(node))) {
                    return false;
                }

                view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, nodePosition)));
                call("OnKeptRequestedAsync");
                return true;
            },
            // A copy of an inline block pasted beside its original takes a fresh id; one moved, by drag or cut, keeps its own.
            transformPasted: (slice, view) => {
                if (view.dragging?.move || slice.size === 0) {
                    return slice;
                }

                return Slice.fromJSON(view.state.schema, withFreshIds(slice.toJSON(), blockIds(view.state.doc), randomId, options.blockFields));
            },
        },
        onUpdate: () => {
            onUpdate();
            refer();
        },
        onTransaction: ({ editor: target }) => report(target),
        onBlur: send,
    });

    let roving = toolbar ? rovingFocus(toolbar, editor) : null;
    let direction = options.dir;

    const setDirection = (lang, dir) => {
        direction = dir;
        editor.view.dom.setAttribute("lang", lang ?? "");
        editor.view.dom.setAttribute("dir", dir);
        toolbar?.setAttribute("dir", dir);
    };

    const describe = (describedBy, invalid) => {
        if (describedBy) {
            editor.view.dom.setAttribute("aria-describedby", describedBy);
        } else {
            editor.view.dom.removeAttribute("aria-describedby");
        }

        editor.view.dom.setAttribute("aria-invalid", String(invalid));
    };

    // A read-only text still takes focus, so that it can be read and scrolled from the keyboard.
    const markEditable = (editable) => {
        editor.view.dom.setAttribute("aria-readonly", String(!editable));
        if (editable) {
            editor.view.dom.removeAttribute("tabindex");
        } else {
            editor.view.dom.setAttribute("tabindex", "0");
        }
    };

    setDirection(options.lang, options.dir);
    describe(options.describedBy, options.invalid);
    markEditable(options.editable);

    // The form's shortcuts save and publish from the document; the change goes to Blazor first.
    const onKeyDown = (event) => {
        if (isMod(event) && (event.key.toLowerCase() === "s" || event.key === "Enter")) {
            send();
        } else if (isMod(event) && !event.shiftKey && !event.altKey && event.key.toLowerCase() === "k") {
            event.preventDefault();
            call("OnLinkRequestedAsync");
        } else if (isMod(event) && event.altKey && !event.shiftKey && !event.getModifierState?.("AltGraph") && ACTIONS[event.code] && editor.isEditable) {
            event.preventDefault();
            call("OnCommandRequestedAsync", ACTIONS[event.code]);
        } else if (event.altKey && event.key === "F10" && roving) {
            event.preventDefault();
            roving.focus();
        }
    };
    editor.view.dom.addEventListener("keydown", onKeyDown);
    report(editor);
    refer();

    // The media or inline block a form or a dialog edits (edit.js): where it was when Blazor asked, so that the changes reach
    // it while focus is in the dialog.
    let editing = null;
    const describeKept = ({ position, node }) => {
        editing = edits.targetOf(position, node);
        const { attrs } = fromEditor({ type: node.type.name, attrs: node.attrs });
        return {
            kind: isMedia(node) ? MEDIA : INLINE_BLOCK,
            attrs: JSON.stringify(attrs ?? {}),
            path: pathOf(editor.state.doc, position),
        };
    };

    const inserted = ({ transaction, position }) => {
        editor.view.dispatch(transaction);
        return describeKept({ position, node: editor.state.doc.nodeAt(position) });
    };

    return {
        // A value Blazor sets from outside the editor, such as the other side of a conflict, replaces the document; one the
        // editor cannot hold whole is refused, and the component shows it read-only.
        setContent: (value) => {
            if (!fitting(editor.schema, value)) {
                return false;
            }

            clearTimeout(timer);
            timer = null;
            pending = false;
            editing = null;
            const next = parse(value);
            editor.commands.setContent(next ? toEditor(next) : null, { emitUpdate: false });
            refer();
            return true;
        },
        setEditable: (editable) => {
            editor.setEditable(editable, false);
            markEditable(editable);
            views.renderAll();
        },
        describe,
        setDirection,
        // The toolbar Blazor drew again, or null once the field is read-only.
        setToolbar: (element) => {
            roving?.dispose();
            toolbar = element;
            roving = toolbar ? rovingFocus(toolbar, editor) : null;
            toolbar?.setAttribute("dir", direction);
        },
        run: (command) => {
            const apply = COMMANDS[command];
            return apply ? apply(editor.chain().focus()).run() : false;
        },
        // After a dialog, focus waits for the component library's own return of focus to the dialog's opener, on a timer of
        // 25 ms, so that it ends in the text; timers of the page run in the order they expire.
        focus: (delay) => {
            if (delay > 0) {
                setTimeout(() => !editor.isDestroyed && editor.commands.focus(), delay);
            } else {
                editor.commands.focus();
            }
        },
        // The change not yet sent, if any, which the component gives the form before a save and as it goes.
        flush: take,
        // The href of the link at the selection, or null.
        link: () => (editor.isActive("link") ? editor.getAttributes("link").href ?? null : null),
        // A link the server would refuse is not set; an empty selection outside a link gets the address as its text. Focus
        // returns once the Enter that confirmed the address has ended: Tiptap focuses at once in Safari and on iOS, iPadOS and
        // Android (Chrome on Android too), where that Enter would then reach the text too and replace the selection (#3651).
        setLink: (href) => {
            const value = href?.trim();
            if (!isSafeHref(value)) {
                return false;
            }

            const chain = editor.chain();
            if (editor.state.selection.empty && !editor.isActive("link")) {
                chain.insertContent({ type: "text", text: value, marks: [{ type: "link", attrs: { href: value } }] }).run();
            } else {
                chain.extendMarkRange("link").setLink({ href: value }).run();
            }

            setTimeout(() => !editor.isDestroyed && editor.commands.focus());
            return true;
        },
        unsetLink: () => editor.chain().focus().extendMarkRange("link").unsetLink().run(),
        // The entry the link at the selection goes to, or null.
        entryLink: () => {
            if (!editor.isActive(ENTRY_LINK)) {
                return null;
            }

            const { entryId, entryType } = editor.getAttributes(ENTRY_LINK);
            return entryId && entryType ? { id: entryId, type: entryType } : null;
        },
        // Links the selection, or the whole entry link it is in, to an entry; an empty selection outside one gets the entry's
        // title as its text.
        setEntryLink: (id, type, text) => {
            const attrs = { entryId: id, entryType: type };
            const chain = editor.chain().focus();
            if (editor.isActive(ENTRY_LINK)) {
                chain.extendMarkRange(ENTRY_LINK).setMark(ENTRY_LINK, attrs);
            } else if (editor.state.selection.empty) {
                chain.insertContent({ type: "text", text: text || id, marks: [{ type: ENTRY_LINK, attrs }] });
            } else {
                chain.setMark(ENTRY_LINK, attrs);
            }

            return chain.run();
        },
        unsetEntryLink: () => editor.chain().focus().extendMarkRange(ENTRY_LINK).unsetMark(ENTRY_LINK).run(),
        setEntryTitle: (type, id, title) => {
            views.setTitle(type, id, title);
            editor.view.dispatch(editor.state.tr.setMeta(entryTitles, true));
        },
        // What Blazor shows of an asset: { state: "ready" | "missing" | "unavailable", preview, name, alt }.
        setMedia: (id, info) => views.setMedia(id, info),
        // The selected media or inline block, as { kind, attrs (JSON), path }, which the next calls change; or null.
        kept: () => {
            const found = selectedKept();
            editing = null;
            return found ? describeKept(found) : null;
        },
        // The attributes of the media or inline block being edited, such as a block's data or a media's alt text.
        updateKept: (attrsJson) => {
            const transaction = edits.updateKept(editor.state, editing, JSON.parse(attrsJson));
            if (!transaction) {
                return false;
            }

            editor.view.dispatch(transaction);
            editing = edits.targetOf(editing.position, editor.state.doc.nodeAt(editing.position));
            return true;
        },
        removeKept: () => {
            const transaction = edits.removeKept(editor.state, editing);
            editing = null;
            if (!transaction) {
                return false;
            }

            editor.view.dispatch(transaction);
            return true;
        },
        // A copy of the inline block being edited, after it, with fresh ids for it and the blocks its data holds (ADR 0002).
        duplicateKept: () => {
            const duplicate = edits.duplicateKept(editor.state, editing, options.blockFields);
            return duplicate ? inserted(duplicate) : null;
        },
        insertMedia: (mediaId) => inserted(edits.insertMedia(editor.state, mediaId)),
        insertBlock: (blockType, dataJson) => inserted(edits.insertBlock(editor.state, blockType, JSON.parse(dataJson))),
        // The references are reported again, as after a change of the content locale, whose texts Blazor reads again.
        referAgain: () => {
            referred = "";
            refer();
        },
        dispose: () => {
            clearTimeout(timer);
            views.clear();
            roving?.dispose();
            editor.view.dom.removeEventListener("keydown", onKeyDown);
            editor.destroy();
        },
    };
}
