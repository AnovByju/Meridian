using System.Text.Json;

namespace Meridian.Core.Engine;

public sealed record SavePointField(string Key, string Label, string Value);

public static class SavePoint
{
    public const int MaxFields = 12;
    public const int MaxValueLength = 12000;

    public static bool Supports(Uri? page) =>
        page is { IsAbsoluteUri: true, UserInfo.Length: 0 } &&
        page.AbsoluteUri.Length <= 4096 &&
        (page.Scheme == "https" || page.Scheme == "http" && page.IsLoopback);

    public static bool Valid(SavePointField? field) =>
        field is { Key.Length: > 0 and <= 2000, Label.Length: > 0 and <= 100,
            Value.Length: > 0 and <= MaxValueLength } && !string.IsNullOrWhiteSpace(field.Value);

    public static bool ValidEdit(SavePointField? field) =>
        field is { Key.Length: > 0 and <= 2000, Label.Length: > 0 and <= 100, Value.Length: <= MaxValueLength };

    public static string ReadScript(Uri page, bool automatic = false) => Script(page, null, automatic);

    public static string ForgetScript(Uri page) => Script(page, null, automatic: true, forget: true);

    public static string RestoreScript(Uri page, IReadOnlyList<SavePointField> fields, bool automatic = false) =>
        Script(page, fields.Where(Valid).DistinctBy(field => field.Key).Take(MaxFields).ToArray(), automatic);

    private static string Script(Uri page, SavePointField[]? restore, bool automatic, bool forget = false)
    {
        if (!Supports(page)) throw new ArgumentException("Save Point requires a secure web page.", nameof(page));
        return "(() => { const expected = " + JsonSerializer.Serialize(page.AbsoluteUri) +
            "; const restore = " + JsonSerializer.Serialize(restore, new JsonSerializerOptions(JsonSerializerDefaults.Web)) +
            "; const automatic = " + (automatic ? "true" : "false") +
            "; const forget = " + (forget ? "true" : "false") + ";" + BrowserCode + "})()";
    }

    // Page content is untrusted. Use DOM-only data, no frames, events, storage, or requests.
    // Return only narrowly recognizable, visibly editable draft text.
    private const string BrowserCode = """
        if (window !== window.top || location.href !== new URL(expected).href) return restore === null ? [] : 0;
        let tracker = null;
        if (automatic) {
            const trackerKey = Symbol.for('meridian.automatic-draft-input.v1');
            tracker = document[trackerKey];
            if (!tracker) {
                tracker = { edited: new WeakSet() };
                Object.defineProperty(document, trackerKey, { value: tracker });
                document.addEventListener('input', event => {
                    if (event.isTrusted && (event.target instanceof HTMLTextAreaElement ||
                        event.target instanceof HTMLInputElement)) tracker.edited.add(event.target);
                }, { capture: true, passive: true });
            }
            if (forget) { tracker.edited = new WeakSet(); return []; }
        }
        const sensitive = /\b(?:password|passcode|passphrase|passwd|otp|pin|secret|token|credential|verification|security|card|cvv|cvc|iban|bank|routing|account|payment|billing|ssn|social security|passport|tax|identity|email|phone|mobile|birth|address|postal|zip|medical)\b/i;
        const safePurpose = /\b(?:essay|statement|description|comments?|feedback|message|cover letter|biography|bio|experience|qualifications?|summary|draft|review|response|reason|motivation|portfolio)\b/i;
        const normalize = s => s.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[^a-z0-9]+/gi, ' ').trim();
        const attribute = (el, name) => el.getAttribute(name) || '';
        const safeValue = value => typeof value === 'string' && value.length <= 12000 && value.trim() !== '' &&
            !/(?:\d[ .-]?){12,18}\d|\b(?:cvv|cvc|otp|password|passphrase|secret key|recovery code|access token)\s*[:=]/i.test(value);
        const fields = new Map(), ambiguous = new Set();
        const elements = document.querySelectorAll('textarea, input');
        if (elements.length > 1000) return restore === null ? [] : 0;
        for (const el of elements) {
            const multi = el instanceof HTMLTextAreaElement;
            if ((!multi && (!(el instanceof HTMLInputElement) || el.type !== 'text' || el.list)) ||
                el.matches(':disabled, [readonly], [inert], [aria-disabled="true"]') ||
                el.closest('[hidden],[inert],[aria-hidden="true"]') || !el.getClientRects().length) continue;
            const style = getComputedStyle(el);
            if (style.visibility !== 'visible' || style.opacity === '0' ||
                (style.webkitTextSecurity && style.webkitTextSecurity !== 'none') ||
                el.getBoundingClientRect().width < 10 || el.getBoundingClientRect().height < 10) continue;
            const autocomplete = attribute(el, 'autocomplete').toLowerCase().trim();
            const mode = attribute(el, 'inputmode').toLowerCase().trim();
            if (!['', 'on', 'off'].includes(autocomplete) || !['', 'text'].includes(mode)) continue;
            const form = el.form;
            if (form) {
                if (attribute(form, 'autocomplete').trim().toLowerCase() === 'off') continue;
                if (Array.from(form.elements).some(other => other.type === 'password' ||
                    /(?:^|\s)(?:cc-\S+|one-time-code|current-password|new-password)(?:\s|$)/i.test(attribute(other, 'autocomplete'))))
                    continue;
                if (new URL(form.action, location.href).origin !== location.origin) continue;
            }
            const name = el.name || '', id = el.id || '';
            if ((!id && !name) || name.length > 100 || id.length > 100) continue;
            const labelled = attribute(el, 'aria-labelledby').split(/\s+/).slice(0, 8)
                .map(item => document.getElementById(item)?.textContent || '').join(' ');
            const labels = Array.from(el.labels || []).slice(0, 8).map(label => label.textContent).join(' ');
            const identity = [id, name, labelled, labels, attribute(el, 'aria-label'), attribute(el, 'title'),
                attribute(el, 'placeholder'), attribute(el, 'class'), form?.id || '', form?.name || ''].join(' ');
            const words = normalize(identity);
            if (!safePurpose.test(normalize([id, name, labelled, labels, attribute(el, 'aria-label')].join(' '))) || sensitive.test(words)) continue;
            const label = (labels.trim() || labelled.trim() || attribute(el, 'aria-label') || normalize(name || id))
                .replace(/\s+/g, ' ').trim().slice(0, 100);
            if (!label) continue;
            const key = JSON.stringify([multi ? 'textarea' : 'text', id, name, label, form?.id || '',
                form?.name || '', form?.method || '', form?.action || '']);
            if (key.length > 2000) continue;
            if (fields.has(key)) ambiguous.add(key);
            else fields.set(key, { el, label, multi });
        }
        if (restore === null) {
            let result = [];
            for (const [key, {el, label}] of fields) {
                if (result.length >= 12) break;
                if (ambiguous.has(key)) continue;
                const value = el.value;
                if (automatic && tracker.edited.has(el)) {
                    if (safeValue(value)) result.push({key, label, value});
                    else if (value.trim() === '') result.push({key, label, value:''});
                } else if (!automatic && value !== el.defaultValue && safeValue(value))
                    result.push({key, label, value});
            }
            return result;
        }
        let applied = 0;
        for (const {key, value} of restore.slice(0, 12)) {
            const match = fields.get(key);
            if (!match || ambiguous.has(key) || match.el.value !== '' || !safeValue(value) ||
                (automatic && tracker.edited.has(match.el)) ||
                (match.el.maxLength >= 0 && value.length > match.el.maxLength)) continue;
            const proto = match.multi ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
            Object.getOwnPropertyDescriptor(proto, 'value').set.call(match.el, value);
            if (match.el.value === value) applied++;
        }
        return applied;
        """;
}
