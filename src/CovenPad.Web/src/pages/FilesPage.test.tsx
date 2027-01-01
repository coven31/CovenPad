// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { api } from '../services/apiClient';
import { useAuthStore } from '../stores/authStore';
import FilesPage from './FilesPage';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('does not request history without file permissions', () => {
  useAuthStore.setState({ permissions: [] });
  const load = vi.spyOn(api, 'get');
  render(<FilesPage />);
  expect(load).not.toHaveBeenCalled();
  expect(screen.queryByLabelText('Очистить историю')).toBeNull();
});

it('keeps the existing list visible when cleanup fails', async () => {
  useAuthStore.setState({ permissions: ['FileReceive'] });
  vi.spyOn(api, 'get').mockResolvedValue([{ id: 'a', originalName: 'saved.txt', direction: 'Download', state: 'Completed', sizeBytes: 11 }]);
  vi.spyOn(api, 'delete').mockRejectedValue(new Error('network'));
  vi.spyOn(window, 'confirm').mockReturnValue(true);
  render(<FilesPage />);
  await screen.findByText('saved.txt');
  fireEvent.click(screen.getByLabelText('Очистить историю'));
  await screen.findByText('Не удалось очистить историю');
  expect(screen.queryByText('saved.txt')).not.toBeNull();
  expect(screen.queryByText('Отправить на компьютер')).toBeNull();
});

it('confirms clearing history and refreshes the surviving active transfer', async () => {
  useAuthStore.setState({ permissions: ['FileSend'] });
  const active = { id: 'a', direction: 'Upload', originalName: 'active.txt', sizeBytes: 15, state: 'Uploading' };
  const completed = { ...active, id: 'b', originalName: 'done.txt', state: 'Completed' };
  vi.spyOn(api, 'get').mockResolvedValueOnce([active, completed]).mockResolvedValue([active]);
  const remove = vi.spyOn(api, 'delete').mockResolvedValue({ removed: 1 });
  vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true);
  render(<FilesPage />);
  await screen.findByText('done.txt');
  const clear = screen.getByLabelText('Очистить историю');
  fireEvent.click(clear);
  expect(remove).not.toHaveBeenCalled();
  fireEvent.click(clear);
  await screen.findByRole('status');
  expect(remove).toHaveBeenCalledWith('/transfers');
  expect(screen.queryByText('done.txt')).toBeNull();
  expect(screen.queryByText('active.txt')).not.toBeNull();
  expect((clear as HTMLButtonElement).disabled).toBe(true);
});
