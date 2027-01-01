import { useEffect, useState } from 'react';
import { Clipboard, Send, Copy, Trash2 } from 'lucide-react';
import { ApiError } from '../services/apiClient';
import { useTextStore } from '../stores/textStore';
import { useAuthStore } from '../stores/authStore';
import { text as translate, useText } from '../stores/preferences';

export default function ClipboardPage() {
  const t = useText();
  const { messages, fetchMessages, send, remove } = useTextStore();
  const [text, setText] = useState('');
  const [status, setStatus] = useState('');
  const [error, setError] = useState('');

  const [sending, setSending] = useState(false);
  const canSend = useAuthStore(s => s.permissions.includes('TextSend'));
  const canReceive = useAuthStore(s => s.permissions.includes('TextReceive'));
  useEffect(() => { if (canSend || canReceive) void fetchMessages(); }, [canSend, canReceive, fetchMessages]);

  const doSend = async () => {
    if (sending) return;
    setError('');
    setStatus('');
    const [ok, err] = validateText(text);
    if (!ok) { setError(err!); return; }
    setSending(true);
    try {
      await send(text);
      setText(current => current === text ? '' : current);
      setStatus(t('Отправлено', 'Sent'));
    } catch (e) { setError(e instanceof ApiError ? e.message : t('Ошибка отправки', 'Could not send message')); }
    finally { setSending(false); }
  };

  const paste = async () => {
    try {
      const clip = await navigator.clipboard.readText();
      setText(current => current + clip);
      setStatus('');
    } catch {
      setStatus(t('Нет доступа к буферу. Удерживайте поле и выберите «Вставить».', 'Clipboard unavailable. Touch and hold the field, then choose Paste.'));
    }
  };

  const copyMessage = async (content: string) => {
    try { await navigator.clipboard.writeText(content); setStatus(t('Скопировано', 'Copied')); }
    catch { setStatus(t('Выделите текст и скопируйте вручную.', 'Select the text and copy it manually.')); }
  };

  return (
    <div>
      <h1>{t('Буфер обмена', 'Clipboard')}</h1>
      {!canSend && !canReceive && <div className="card text-secondary">{t('Нет доступа к обмену текстом.', 'Text sharing is disabled for this device.')}</div>}
      {canSend && <div className="card">
        <textarea
          className="input" value={text} onChange={(e) => setText(e.target.value)}
          placeholder={t('Введите сообщение…', 'Enter a message…')} aria-label={t('Сообщение', 'Message')} rows={6} style={{ minHeight: 160, resize: 'vertical' }}
        />
        <div className="text-secondary" style={{ marginTop: 6, textAlign: 'right' }}>{text.length} / 100000</div>
        <div className="btn-grid">
          <button className="btn" onClick={() => void paste()}><Clipboard size={18} /> {t('Вставить', 'Paste')}</button>
          <button className="btn" onClick={() => setText('')}>{t('Очистить', 'Clear')}</button>
          <button className="btn btn-primary btn-full" onClick={() => void doSend()} disabled={sending || !text.trim()}><Send size={18} /> {t('Отправить', 'Send')}</button>
        </div>
      </div>}
      {status && <p className="text-secondary" role="status">{status}</p>}
      {error && <p className="text-error" role="alert">{error}</p>}

      {(canReceive || canSend) && <h2>{t('Сообщения', 'Messages')}</h2>}
      {messages.length === 0 && (canReceive || canSend) && <div className="card text-secondary">{t('Сообщений нет', 'No messages')}</div>}
      {messages.filter(m => m.direction === 'Download' ? canReceive : canSend).map((m) => (
        <div key={m.id} className="card">
          <div className="text-secondary">
            {m.direction === 'Download' ? t('С компьютера', 'From PC') : t('Отправлено', 'Sent')} · {new Date(m.createdAt).toLocaleString(t('ru-RU', 'en-US'))}
          </div>
          <div style={{ marginTop: 8, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{m.content}</div>
          <div className="row" style={{ marginTop: 10 }}>
            <button className="btn" onClick={() => void copyMessage(m.content)}><Copy size={16} /> {t('Копировать', 'Copy')}</button>
            <div className="spacer" />
            <button className="btn" aria-label={t('Удалить сообщение', 'Delete message')} onClick={() => void remove(m.id).catch(() => setError(t('Не удалось удалить сообщение.', 'Could not delete the message.')))}><Trash2 size={16} /></button>
          </div>
        </div>
      ))}
    </div>
  );
}

export function validateText(content: string): [boolean, string | null] {
  if (!content.trim()) return [false, translate('Сообщение пусто', 'The message is empty')];
  if (content.length > 100000) return [false, translate('Превышен лимит в 100000 символов', 'Message exceeds 100,000 characters')];
  return [true, null];
}
