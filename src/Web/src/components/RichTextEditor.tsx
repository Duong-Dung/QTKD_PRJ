import React, { useEffect, useRef, useState } from 'react';
import {
  AlignCenter,
  AlignJustify,
  AlignLeft,
  AlignRight,
  Bold,
  Italic,
  Link2,
  List,
  ListOrdered,
  Redo2,
  RemoveFormatting,
  Strikethrough,
  Underline,
  Undo2,
} from 'lucide-react';

const ALLOWED_TAGS = new Set([
  'P',
  'BR',
  'B',
  'STRONG',
  'I',
  'EM',
  'U',
  'S',
  'STRIKE',
  'H1',
  'H2',
  'H3',
  'H4',
  'UL',
  'OL',
  'LI',
  'DIV',
  'SPAN',
  'A',
]);

const ALLOWED_ALIGN = new Set(['left', 'center', 'right', 'justify']);

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

export const DEFAULT_LOGISTICS_SERVICE_TERMS =
  '<h3>1. Phạm vi dịch vụ</h3><ul><li>Bên B thực hiện <b>vận chuyển, bốc dỡ và lưu bãi</b> hàng hóa đúng tiêu chuẩn kỹ thuật, tiến độ và địa điểm đã thỏa thuận.</li><li>Bên B chịu trách nhiệm đảm bảo <b>an toàn hàng hóa</b> trong suốt quá trình tiếp nhận và giao nhận.</li></ul><h3>2. Nghĩa vụ của Bên A</h3><ul><li>Cung cấp đầy đủ chứng từ và thông tin lô hàng chính xác, kịp thời.</li><li><b>Thanh toán đúng hạn</b> theo bảng giá, sản lượng đã chốt kỳ và giải phóng phương tiện đúng quy định.</li></ul><h3>3. Bồi thường và miễn trừ</h3><ul><li>Mọi tổn thất do lỗi của Bên B được bồi thường theo biên bản giám định thực tế.</li><li>Hai bên được miễn trừ trách nhiệm trong trường hợp <b>bất khả kháng</b> (thiên tai, đình công, quyết định cơ quan nhà nước) có thông báo bằng văn bản.</li></ul><h3>4. Giải quyết tranh chấp</h3><p>Tranh chấp phát sinh ưu tiên giải quyết bằng <b>thương lượng</b>; nếu không đạt được thỏa thuận sẽ chuyển đến cơ quan có thẩm quyền theo pháp luật Việt Nam.</p>';

export function looksLikeHtml(value: string): boolean {
  return /<\/?[a-z][\s\S]*>/i.test(value);
}

export function sanitizeRichHtml(raw: string): string {
  if (!raw) return '';
  if (!looksLikeHtml(raw)) {
    return escapeHtml(raw).replace(/\n/g, '<br>');
  }

  const parser = new DOMParser();
  const doc = parser.parseFromString(`<div>${raw}</div>`, 'text/html');
  const root = doc.body.firstElementChild;
  if (!root) return '';

  const cleanNode = (node: Node): string => {
    if (node.nodeType === Node.TEXT_NODE) {
      return escapeHtml(node.textContent ?? '');
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return '';

    const el = node as HTMLElement;
    const tag = el.tagName.toUpperCase();
    const inner = Array.from(el.childNodes).map(cleanNode).join('');

    if (!ALLOWED_TAGS.has(tag)) {
      return inner;
    }

    if (tag === 'BR') return '<br>';

    const attrs: string[] = [];
    const textAlign = el.style?.textAlign?.toLowerCase();
    if (textAlign && ALLOWED_ALIGN.has(textAlign)) {
      attrs.push(`style="text-align:${textAlign}"`);
    }

    if (tag === 'A') {
      const href = el.getAttribute('href')?.trim() ?? '';
      if (/^https?:\/\//i.test(href) || /^mailto:/i.test(href)) {
        attrs.push(`href="${escapeHtml(href)}"`);
        attrs.push('target="_blank"');
        attrs.push('rel="noopener noreferrer"');
      }
    }

    const lower = tag.toLowerCase();
    const attrStr = attrs.length ? ` ${attrs.join(' ')}` : '';
    return `<${lower}${attrStr}>${inner}</${lower}>`;
  };

  return Array.from(root.childNodes).map(cleanNode).join('');
}

export function stripHtmlText(value: string): string {
  if (!value) return '';
  if (!looksLikeHtml(value)) return value.trim();
  const parser = new DOMParser();
  const doc = parser.parseFromString(value, 'text/html');
  return (doc.body.textContent ?? '').replace(/\u00A0/g, ' ').trim();
}

interface RichTextEditorProps {
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  maxLength?: number;
  minHeight?: number;
}

export const RichTextEditor: React.FC<RichTextEditorProps> = ({
  value,
  onChange,
  placeholder = 'Nhập nội dung điều khoản...',
  maxLength = 2000,
  minHeight = 170,
}) => {
  const editorRef = useRef<HTMLDivElement | null>(null);
  const lastHtmlRef = useRef<string>('');
  const [blockType, setBlockType] = useState<'P' | 'H1' | 'H2' | 'H3'>('P');
  const [focused, setFocused] = useState(false);

  // Sync external value changes (e.g., loading a contract, reset/discard)
  useEffect(() => {
    const el = editorRef.current;
    if (!el) return;
    if (value !== lastHtmlRef.current) {
      const safe = value ? sanitizeRichHtml(value) : '';
      el.innerHTML = safe;
      lastHtmlRef.current = value;
    }
  }, [value]);

  const emitChange = () => {
    const el = editorRef.current;
    if (!el) return;
    const text = (el.textContent ?? '').replace(/\u00A0/g, ' ').trim();
    const nextHtml = text.length === 0 ? '' : el.innerHTML;
    lastHtmlRef.current = nextHtml;
    onChange(nextHtml);
  };

  const runCommand = (command: string, commandValue?: string) => {
    const el = editorRef.current;
    if (!el) return;
    el.focus();
    document.execCommand(command, false, commandValue);
    emitChange();
  };

  const handleHeadingChange = (nextTag: 'P' | 'H1' | 'H2' | 'H3') => {
    setBlockType(nextTag);
    runCommand('formatBlock', `<${nextTag}>`);
  };

  const handleInsertLink = () => {
    const raw = window.prompt('Nhập đường dẫn URL (bắt đầu bằng https:// hoặc http://):');
    if (!raw) return;
    const trimmed = raw.trim();
    if (!/^https?:\/\//i.test(trimmed) && !/^mailto:/i.test(trimmed)) {
      window.alert('URL không hợp lệ. Vui lòng bắt đầu bằng https:// hoặc http://.');
      return;
    }
    runCommand('createLink', trimmed);
  };

  const charLength = value.length;
  const isOverLimit = maxLength > 0 && charLength > maxLength;
  const isEmpty = stripHtmlText(value).length === 0;

  return (
    <div
      className={`overflow-hidden rounded-xl border bg-white transition ${
        isOverLimit
          ? 'border-red-300 ring-2 ring-red-100'
          : focused
            ? 'border-blue-500 ring-2 ring-blue-500/15'
            : 'border-[#E5E7EB]'
      }`}
    >
      {/* Toolbar */}
      <div className="flex flex-wrap items-center gap-0.5 border-b border-slate-200 bg-slate-50 px-2 py-1.5">
        <select
          value={blockType}
          onChange={(e) => handleHeadingChange(e.target.value as 'P' | 'H1' | 'H2' | 'H3')}
          aria-label="Kiểu đoạn văn"
          title="Kiểu tiêu đề / đoạn văn"
          className="h-7 rounded-md border border-slate-200 bg-white px-2 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
        >
          <option value="P">Văn bản</option>
          <option value="H1">Tiêu đề 1</option>
          <option value="H2">Tiêu đề 2</option>
          <option value="H3">Tiêu đề 3</option>
        </select>

        <Divider />

        <ToolbarButton label="In đậm (Ctrl+B)" onClick={() => runCommand('bold')}>
          <Bold className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="In nghiêng (Ctrl+I)" onClick={() => runCommand('italic')}>
          <Italic className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Gạch chân (Ctrl+U)" onClick={() => runCommand('underline')}>
          <Underline className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Gạch ngang" onClick={() => runCommand('strikeThrough')}>
          <Strikethrough className="h-3.5 w-3.5" />
        </ToolbarButton>

        <Divider />

        <ToolbarButton label="Danh sách dấu chấm" onClick={() => runCommand('insertUnorderedList')}>
          <List className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Danh sách đánh số" onClick={() => runCommand('insertOrderedList')}>
          <ListOrdered className="h-3.5 w-3.5" />
        </ToolbarButton>

        <Divider />

        <ToolbarButton label="Căn trái" onClick={() => runCommand('justifyLeft')}>
          <AlignLeft className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Căn giữa" onClick={() => runCommand('justifyCenter')}>
          <AlignCenter className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Căn phải" onClick={() => runCommand('justifyRight')}>
          <AlignRight className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Căn đều hai bên" onClick={() => runCommand('justifyFull')}>
          <AlignJustify className="h-3.5 w-3.5" />
        </ToolbarButton>

        <Divider />

        <ToolbarButton label="Chèn liên kết" onClick={handleInsertLink}>
          <Link2 className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Xóa định dạng" onClick={() => runCommand('removeFormat')}>
          <RemoveFormatting className="h-3.5 w-3.5" />
        </ToolbarButton>

        <Divider />

        <ToolbarButton label="Hoàn tác (Ctrl+Z)" onClick={() => runCommand('undo')}>
          <Undo2 className="h-3.5 w-3.5" />
        </ToolbarButton>
        <ToolbarButton label="Làm lại (Ctrl+Y)" onClick={() => runCommand('redo')}>
          <Redo2 className="h-3.5 w-3.5" />
        </ToolbarButton>
      </div>

      {/* Editable Area */}
      <div className="relative">
        {isEmpty && !focused && (
          <div className="pointer-events-none absolute left-3.5 top-3 text-xs text-slate-400">
            {placeholder}
          </div>
        )}
        <div
          ref={editorRef}
          contentEditable
          suppressContentEditableWarning
          role="textbox"
          aria-multiline="true"
          onInput={emitChange}
          onFocus={() => setFocused(true)}
          onBlur={() => {
            setFocused(false);
            emitChange();
          }}
          style={{ minHeight }}
          className="rich-text-content px-3.5 py-3 text-xs leading-relaxed text-slate-900 focus:outline-none"
        />
      </div>

      {/* Footer counter */}
      <div className="flex items-center justify-between border-t border-slate-100 bg-slate-50/70 px-3 py-1 text-[11px]">
        <span className={isOverLimit ? 'font-semibold text-red-600' : 'text-slate-500'}>
          {charLength} / {maxLength} ký tự
        </span>
      </div>
    </div>
  );
};

interface RichTextViewerProps {
  value?: string | null;
  fallback?: string;
  className?: string;
}

export const RichTextViewer: React.FC<RichTextViewerProps> = ({
  value,
  fallback = 'Chưa cập nhật',
  className = '',
}) => {
  const raw = value?.trim() ?? '';
  if (!raw) {
    return <span className={`text-slate-400 ${className}`}>{fallback}</span>;
  }

  const sanitized = sanitizeRichHtml(raw);
  return (
    <div
      className={`rich-text-content ${className}`}
      dangerouslySetInnerHTML={{ __html: sanitized }}
    />
  );
};

const Divider: React.FC = () => <span className="mx-1 h-4 w-px bg-slate-200" />;

const ToolbarButton: React.FC<{
  label: string;
  onClick: () => void;
  children: React.ReactNode;
}> = ({ label, onClick, children }) => (
  <button
    type="button"
    title={label}
    aria-label={label}
    onMouseDown={(e) => {
      // Keep selection active inside contentEditable when clicking toolbar buttons
      e.preventDefault();
      onClick();
    }}
    className="inline-flex h-7 w-7 items-center justify-center rounded-md text-slate-600 transition hover:bg-white hover:text-slate-900 hover:shadow-sm"
  >
    {children}
  </button>
);
