import { useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { ArrowDown, ArrowLeft, ArrowRight, ArrowUp, ChevronDown, CornerDownLeft, Delete } from 'lucide-react';
import { keyboardKeys, keyboardShortcuts, maxKeyboardText, type DesktopKey, type KeyboardCommand } from '../services/apiClient';
import { useText } from '../stores/preferences';

// Keep one invisible character in the native field so iOS can delete backwards even after a flush.
const anchor = '\u200b';
const navigation = [
  ['Escape', 'Esc'], ['Tab', 'Tab'], ['ArrowLeft', <ArrowLeft />],
  ['ArrowUp', <ArrowUp />], ['ArrowDown', <ArrowDown />], ['ArrowRight', <ArrowRight />],
] as const;

export default function DesktopKeyboard({ send, error, close }: {
  send: (command: KeyboardCommand) => boolean;
  error: string;
  close: () => void;
}) {
  const t = useText();
  const field = useRef<HTMLInputElement>(null);
  const composing = useRef(false);
  const [shortcuts, setShortcuts] = useState(false);
  const [warning, setWarning] = useState('');
  const shortcutNames = [t('Выделить всё', 'Select all'), t('Вырезать', 'Cut'), t('Копировать', 'Copy'),
    t('Вставить на ПК', 'Paste on PC'), t('Отменить', 'Undo'), t('Повторить', 'Redo')];

  function focus() {
    const input = field.current!;
    input.focus({ preventScroll: true });
    if (!composing.current) input.setSelectionRange(input.value.length, input.value.length);
  }

  useLayoutEffect(() => {
    focus();
    // The iOS keyboard shrinks the visual viewport without changing 100dvh.
    const root = field.current!.closest<HTMLElement>('.desktop-live');
    const viewport = window.visualViewport;
    if (!root || !viewport) return;
    const resize = () => {
      root.style.setProperty('--keyboard-top', `${viewport.offsetTop}px`);
      root.style.setProperty('--keyboard-height', `${viewport.height}px`);
    };
    resize();
    viewport.addEventListener('resize', resize);
    viewport.addEventListener('scroll', resize);
    return () => {
      viewport.removeEventListener('resize', resize);
      viewport.removeEventListener('scroll', resize);
      root.style.removeProperty('--keyboard-top');
      root.style.removeProperty('--keyboard-height');
    };
  }, []);

  function transmit(command: KeyboardCommand) {
    if ('text' in command) {
      if (!command.text) return;
      if (command.text.length > maxKeyboardText || /[\p{Cc}\p{Cs}\u2028\u2029]/u.test(command.text)) {
        setWarning(t('Введите одну строку до 256 символов.', 'Enter one line of up to 256 characters.'));
        return;
      }
    }
    setWarning(send(command) ? '' : t('Ввод не отправлен. Проверьте подключение.', 'Input was not sent. Check the connection.'));
  }

  function keyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (composing.current || event.nativeEvent.isComposing || event.altKey || event.metaKey || event.shiftKey) return;
    const key = event.ctrlKey
      ? keyboardShortcuts.find(k => k === `Ctrl+${event.key.toUpperCase()}`)
      : keyboardKeys.find(k => k === event.key);
    if (!key) return;
    event.preventDefault();
    event.stopPropagation();
    transmit({ key });
  }

  function press(key: DesktopKey) {
    focus();
    if (!composing.current) transmit({ key });
  }

  return (
    <div className="desktop-keyboard" role="group" aria-label={t('Клавиатура Windows', 'Windows keyboard')}>
      {(warning || error) && <div role="alert" className="text-error">{warning || error}</div>}
      <div className="keyboard-entry">
        <label>
          <input ref={field} className="input" type="text" inputMode="text" defaultValue={anchor}
            autoCapitalize="none" autoComplete="off" autoCorrect="off" spellCheck={false}
            aria-label={t('Ввод в активное окно Windows', 'Type in the active window')}
            onKeyDown={keyDown}
            onCompositionStart={event => {
              composing.current = true;
              event.currentTarget.dataset.composing = 'true';
            }}
            onCompositionEnd={event => {
              composing.current = false;
              delete event.currentTarget.dataset.composing;
              event.currentTarget.value = anchor;
              if (event.data) transmit({ text: event.data });
            }}
            onPaste={event => {
              event.preventDefault();
              if (!composing.current) transmit({ text: event.clipboardData.getData('text/plain') });
            }}
            onInput={event => {
              const native = event.nativeEvent as InputEvent;
              if (composing.current || native.isComposing) return;
              const input = event.currentTarget;
              const value = input.value;
              input.value = anchor;
              if (native.inputType === 'insertFromComposition') return;
              if (!value && native.inputType === 'deleteContentBackward') transmit({ key: 'Backspace' });
              else transmit({ text: value.replace(anchor, '') });
            }} />
          <span aria-hidden="true">{t('Ввод на ПК', 'Type on PC')}</span>
        </label>
        <button className="btn" aria-label={t('Сочетания Ctrl', 'Ctrl shortcuts')} aria-pressed={shortcuts}
          onPointerDown={e => e.preventDefault()} onClick={() => { focus(); setShortcuts(!shortcuts); }}>Ctrl</button>
        <button className="btn" aria-label="Backspace" onPointerDown={e => e.preventDefault()} onClick={() => press('Backspace')}><Delete /></button>
        <button className="btn btn-primary" aria-label="Enter" onPointerDown={e => e.preventDefault()} onClick={() => press('Enter')}><CornerDownLeft /></button>
        <button className="btn" aria-label={t('Закрыть клавиатуру', 'Close keyboard')} onClick={close}><ChevronDown /></button>
      </div>
      <div className="keyboard-keys">
        {shortcuts ? keyboardShortcuts.map((key, index) => (
          <button key={key} className="btn" aria-label={`${key} · ${shortcutNames[index]}`}
            onPointerDown={e => e.preventDefault()} onClick={() => press(key)}>{key}</button>
        )) : navigation.map(([key, label]) => (
          <button key={key} className="btn" aria-label={key}
            onPointerDown={e => e.preventDefault()} onClick={() => press(key)}>{label}</button>
        ))}
      </div>
    </div>
  );
}
