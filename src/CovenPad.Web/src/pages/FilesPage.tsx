import { useEffect, useRef, useState } from 'react';
import { ArrowDownToLine, ArrowUpFromLine, Check, Download, Pause, Play, RefreshCw, RotateCcw, Trash2, Upload, X } from 'lucide-react';
import { api, ApiError, friendlyMessage } from '../services/apiClient';
import type { TransferInfo } from '../types/api';
import { useTransferHistory } from './useTransferHistory';
import { useText, type Translate } from '../stores/preferences';
import {
  cancelUpload, clearCompleted, forgetUpload, pauseUpload, queueFiles, retryUpload,
  useUploadQueue, type UploadJob,
} from '../stores/uploadQueue';

const finished = new Set(['Completed', 'Cancelled', 'Failed']);

function stateLabel(state: string, t: Translate) {
  const states: Record<string, string> = {
    created: t('Создано', 'Created'), queued: t('В очереди', 'Queued'), uploading: t('Отправка', 'Uploading'),
    sending: t('Отправка', 'Uploading'), downloading: t('Получение', 'Downloading'), paused: t('Пауза', 'Paused'),
    interrupted: t('Соединение прервано', 'Interrupted'), verifying: t('Проверка на ПК', 'Verifying on PC'),
    completed: t('Передано', 'Complete'), cancelled: t('Отменено', 'Cancelled'), failed: t('Ошибка', 'Failed'),
    hashing: t('Проверка файла', 'Checking file'), starting: t('Подготовка на ПК', 'Preparing on PC'),
    cancelling: t('Отмена', 'Cancelling'),
  };
  return states[state.toLowerCase()] ?? state;
}

function formatBytes(bytes: number, t: Translate) {
  const units = [t('Б', 'B'), t('КиБ', 'KiB'), t('МиБ', 'MiB'), t('ГиБ', 'GiB')];
  if (!Number.isFinite(bytes) || bytes <= 0) return `0 ${units[0]}`;
  const i = Math.max(0, Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1));
  const amount = (bytes / Math.pow(1024, i)).toFixed(i === 0 ? 0 : 1).replace('.', t(',', '.'));
  return `${amount} ${units[i]}`;
}

function timeLeft(seconds: number, t: Translate) {
  if (seconds >= 3600) return `${Math.floor(seconds / 3600)} ${t('ч', 'h')} ${Math.floor(seconds % 3600 / 60)} ${t('мин', 'min')}`;
  if (seconds >= 60) return `${Math.floor(seconds / 60)} ${t('мин', 'min')} ${seconds % 60} ${t('с', 's')}`;
  return `${seconds} ${t('с', 's')}`;
}

function ProgressBar({ value }: { value: number }) {
  const progress = Math.min(100, Math.max(0, value || 0));
  const t = useText();
  return <div className="transfer-bar" role="progressbar" aria-label={t('Прогресс', 'Progress')} aria-valuenow={Math.floor(progress)}>
    <div style={{ width: `${progress}%` }} />
  </div>;
}

function JobRow({ job, select }: { job: UploadJob; select: (id: string) => void }) {
  const t = useText();
  const done = job.step === 'completed';
  const percent = done ? 100 : job.size ? Math.floor(100 * job.bytes / job.size) : 0;
  const retry = job.step === 'failed' || job.step === 'paused';
  const busy = ['starting', 'cancelling', 'verifying'].includes(job.step);
  const cancel = () => {
    if (!job.transferId || window.confirm(t(`Отменить передачу «${job.name}» и удалить незавершённую копию?`,
      `Cancel the upload of “${job.name}” and delete the incomplete copy?`))) void cancelUpload(job);
  };
  return <article className="card transfer-entry">
    <div className="row">
      <div className="transfer-description">
        <strong className="ellipsis">{job.name}</strong>
        <span className="text-secondary">{stateLabel(job.step, t)} · {percent}% · {formatBytes(job.size, t)}</span>
      </div>
      {done ? <Check className="text-success" /> : !busy && <>
        <button className="btn square" aria-label={`${retry ? t('Продолжить', 'Resume') : t('Пауза', 'Pause')} ${job.name}`}
          onClick={() => retry ? retryUpload(job.key) : pauseUpload(job.key)}>
          {retry ? <Play size={18} /> : <Pause size={18} />}
        </button>
        <button className="btn square" aria-label={`${t('Отменить передачу', 'Cancel upload')} ${job.name}`} onClick={cancel}><X size={18} /></button>
      </>}
    </div>
    {!done && <ProgressBar value={percent} />}
    {job.step === 'sending' && job.speed > 0 && <div className="rate">
      {formatBytes(job.speed, t)}/{t('с', 's')}
      {job.eta !== undefined && job.eta > 0 && ` · ${t(`осталось: ${timeLeft(job.eta, t)}`, `${timeLeft(job.eta, t)} left`)}`}
    </div>}
    {job.step === 'failed' && <>
      <p className="text-error" role="alert">{job.error}</p>
      <div className="row transfer-actions">
        {job.transferId && <button className="btn" onClick={() => select(job.transferId!)}>{t('Выбрать заново', 'Select again')}</button>}
        <button className="btn" onClick={() => forgetUpload(job.key)}>{t('Убрать из очереди', 'Dismiss')}</button>
      </div>
    </>}
  </article>;
}

export default function FilesPage() {
  const t = useText();
  const { transfers, historyError, refresh, deviceId, canSend, canReceive } = useTransferHistory();
  const [error, setError] = useState('');
  const [clearing, setClearing] = useState(false);
  const [notice, setNotice] = useState('');
  const fileInput = useRef<HTMLInputElement>(null);
  const resumeInput = useRef<HTMLInputElement>(null);
  const resumeId = useRef<string>();
  const canAccess = canSend || canReceive;
  const { jobs, blockedAt } = useUploadQueue();

  useEffect(() => {
    setNotice('');
    setError('');
    resumeId.current = undefined;
  }, [deviceId, canSend, canReceive]);

  async function clearHistory() {
    if (clearing || !window.confirm(t('Очистить историю этого устройства на телефоне и ПК? Файлы и активные передачи сохранятся. Ссылки из истории перестанут работать.',
      'Clear this device’s history on both devices? Files and active transfers will be kept. Old download links will stop working.'))) return;
    setClearing(true);
    setError('');
    setNotice('');
    try {
      const { removed } = await api.delete<{ removed: number }>('/transfers');
      clearCompleted();
      setNotice(t(`Удалено записей: ${removed}. Файлы на компьютере сохранены.`, `Entries removed: ${removed}. Files on the PC were kept.`));
      await refresh();
    } catch (err) { setError(err instanceof ApiError ? err.message : t('Не удалось очистить историю', 'Could not clear the history.')); }
    finally { setClearing(false); }
  }

  async function cancel(item: TransferInfo) {
    if (!window.confirm(t(`Отменить передачу «${item.originalName}» и удалить её незавершённую копию?`,
      `Cancel the upload of “${item.originalName}” and delete its incomplete copy?`))) return;
    setError('');
    try {
      await api.post(`/transfers/${encodeURIComponent(item.id)}/cancel`);
      await refresh();
    } catch (err) { setError(err instanceof ApiError ? err.message : t('Не удалось отменить передачу', 'Could not cancel the upload.')); }
  }

  function choose(id: string) {
    resumeId.current = id;
    resumeInput.current?.click();
  }
  function add(input: HTMLInputElement, id?: string) {
    if (input.files?.length) {
      setError('');
      setNotice('');
      queueFiles(Array.from(input.files), id);
    }
    input.value = '';
  }

  if (!canAccess) return <div><h1>{t('Файлы', 'Files')}</h1>
    <p className="card text-secondary">{t('Нет доступа к передаче файлов.', 'File transfers are disabled for this device.')}</p></div>;
  const queued = new Set(jobs.map(j => j.transferId));
  const history = transfers.filter(item => !queued.has(item.id) && (item.direction === 'Upload' ? canSend : canReceive));
  return (
    <div className="files-page">
      <h1>{t('Файлы', 'Files')}</h1>
      {canSend && <>
        <button className="btn btn-primary files-pick" onClick={() => fileInput.current?.click()}>
          <Upload size={20} /> {t('Отправить на компьютер', 'Send to computer')}
        </button>
        <input ref={fileInput} type="file" multiple hidden onChange={e => add(e.currentTarget)} />
        <input ref={resumeInput} type="file" hidden onChange={e => add(e.currentTarget, resumeId.current)} />
      </>}
      {error && <p role="alert" className="text-error">{error}</p>}
      {notice && <p role="status" className="text-success">{notice}</p>}
      {canSend && jobs.length > 0 && <>
        <div className="row files-title">
          <h2>{t('Очередь', 'Queue')} · {jobs.length}</h2><div className="spacer" />
          {jobs.some(job => job.step === 'completed') && <button className="btn" onClick={clearCompleted}>{t('Скрыть готовые', 'Hide finished')}</button>}
        </div>
        {blockedAt && jobs.some(job => job.step === 'queued' && !job.transferId) &&
          <p role="status" className="text-secondary">{friendlyMessage(409, 'transfer_limit')}</p>}
        {jobs.map(job => <JobRow key={job.key} job={job} select={choose} />)}
      </>}
      <div className="row files-title">
        <h2>{t('Передачи', 'Transfers')}</h2><div className="spacer" />
        <button className="btn square" aria-label={t('Обновить передачи', 'Refresh transfers')} onClick={() => void refresh()}><RefreshCw size={17} /></button>
        <button className="btn" aria-label={t('Очистить историю', 'Clear history')}
          disabled={clearing || !transfers.some(item => finished.has(item.state))} onClick={() => void clearHistory()}>
          <Trash2 size={17} /> {t('Очистить', 'Clear')}
        </button>
      </div>
      {historyError && <p className="text-error" role="alert">{historyError}</p>}
      {!historyError && history.length === 0 && <div className="card text-secondary">{t('Передач пока нет', 'No other transfers yet.')}</div>}
      {history.map(item => {
        const resume = item.direction === 'Upload' && !finished.has(item.state);
        return <article key={item.id} className="card transfer-entry">
          <div className="row">
            <div className="direction-icon">{item.direction === 'Upload' ? <ArrowUpFromLine size={18} /> : <ArrowDownToLine size={18} />}</div>
            <div className="transfer-description">
              <strong className="ellipsis">{item.originalName}</strong>
              <span className="text-secondary">{item.direction === 'Download' && item.state === 'Completed'
                ? t('Можно скачать', 'Ready to download') : resume
                  ? t('Не завершено', 'Incomplete') : stateLabel(item.state, t)} · {formatBytes(item.sizeBytes, t)}</span>
            </div>
            {item.direction === 'Download' && item.state === 'Completed' && (
              <a className="btn square" aria-label={`${t('Скачать', 'Download')} ${item.originalName}`}
                href={`/api/v1/transfers/${encodeURIComponent(item.id)}/download`}><Download size={18} /></a>
            )}
            {resume && <button className="btn square" aria-label={`${t('Отменить передачу', 'Cancel upload')} ${item.originalName}`}
              onClick={() => void cancel(item)}><X size={18} /></button>}
          </div>
          {resume && <>
            <ProgressBar value={item.progressPercent} />
            <p className="text-secondary">{t('Выберите исходный файл. Уже полученные части будут проверены и пропущены.',
              'Select the original file. Chunks already on your PC will be checked and skipped.')}</p>
            <button className="btn" onClick={() => choose(item.id)}><RotateCcw size={16} />{t('Продолжить', 'Resume')}</button>
          </>}
        </article>;
      })}
    </div>
  );
}
