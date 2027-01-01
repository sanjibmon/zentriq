import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ConfirmProvider, useConfirm } from './Confirm';
import { Modal } from './Modal';
import { ToastProvider, useToast } from './Toast';

describe('Modal', () => {
  function Host({ onClose = () => undefined }: { onClose?: () => void }) {
    const [open, setOpen] = useState(false);
    return (<>
      <button type="button" onClick={() => setOpen(true)}>Open</button>
      {open && <Modal title="edit device" onClose={() => { onClose(); setOpen(false); }} footer={<button type="button">Save</button>}><input aria-label="Name" /></Modal>}
    </>);
  }

  it('opens with its title, labelled for screen readers', async () => {
    render(<Host />);
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(screen.getByRole('dialog', { name: 'Edit Device' })).toHaveAttribute('aria-modal', 'true');
  });

  it('closes on Escape and on the close button, and returns focus to the opener', async () => {
    const onClose = vi.fn();
    render(<Host onClose={onClose} />);
    const opener = screen.getByRole('button', { name: 'Open' });
    await userEvent.click(opener);
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(opener).toHaveFocus();
    await userEvent.click(opener);
    await userEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(onClose).toHaveBeenCalledTimes(2);
  });

  it('returns focus to the opener also when a field takes the focus at once (autoFocus)', async () => {
    function WithField() {
      const [open, setOpen] = useState(false);
      return <><button type="button" onClick={() => setOpen(true)}>Open</button>{open && <Modal title="x" onClose={() => setOpen(false)}><input aria-label="Name" autoFocus /></Modal>}</>;
    }
    render(<WithField />);
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(screen.getByLabelText('Name')).toHaveFocus();
    await userEvent.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'Open' })).toHaveFocus();
  });

  it('keeps Tab inside the dialog', async () => {
    render(<Host />);
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    const close = screen.getByRole('button', { name: 'Close' });
    const save = screen.getByRole('button', { name: 'Save' });
    save.focus();
    await userEvent.tab();
    expect(close).toHaveFocus();
    await userEvent.tab({ shift: true });
    expect(save).toHaveFocus();
  });
});

describe('Confirm', () => {
  function Ask({ onAnswer, danger }: { onAnswer: (v: string | null) => void; danger?: boolean }) {
    const confirm = useConfirm();
    return <button type="button" onClick={() => void confirm({ title: 'Delete device?', message: 'It will be removed.', danger }).then(onAnswer)}>Delete</button>;
  }

  it('resolves with "yes" when confirmed and null when cancelled (calling convention unchanged)', async () => {
    const onAnswer = vi.fn();
    render(<ConfirmProvider><Ask onAnswer={onAnswer} danger /></ConfirmProvider>);
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(screen.getByRole('alertdialog', { name: 'Delete device?' })).toBeInTheDocument();
    expect(screen.getByText(/cannot be undone/)).toBeInTheDocument();
    await userEvent.click(screen.getAllByRole('button', { name: 'Delete' }).at(-1)!);
    expect(onAnswer).toHaveBeenLastCalledWith('yes');
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onAnswer).toHaveBeenLastCalledWith(null);
  });
});

describe('Toast', () => {
  function Fire({ tone, duration }: { tone?: 'ok' | 'crit'; duration?: number }) {
    const toast = useToast();
    return <button type="button" onClick={() => toast.show({ tone, message: 'Saved.', title: 'Done', duration })}>Notify</button>;
  }

  it('shows a polite status toast that closes by itself', () => {
    vi.useFakeTimers();
    try {
      render(<ToastProvider><Fire tone="ok" /></ToastProvider>);
      act(() => { screen.getByRole('button', { name: 'Notify' }).click(); });
      expect(screen.getByRole('status')).toHaveTextContent('Saved.');
      act(() => { vi.advanceTimersByTime(5100); });
      expect(screen.queryByText('Saved.')).toBeNull();
    } finally { vi.useRealTimers(); }
  });

  it('keeps critical toasts until dismissed, announced as alerts', async () => {
    render(<ToastProvider><Fire tone="crit" /></ToastProvider>);
    await userEvent.click(screen.getByRole('button', { name: 'Notify' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Saved.');
    await userEvent.click(screen.getByRole('button', { name: 'Dismiss notification' }));
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('shows at most four toasts', async () => {
    render(<ToastProvider><Fire duration={0} /></ToastProvider>);
    for (let i = 0; i < 6; i++) await userEvent.click(screen.getByRole('button', { name: 'Notify' }));
    expect(screen.getAllByRole('status')).toHaveLength(4);
  });

  it('requires the provider', () => {
    const spy = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    expect(() => render(<Fire />)).toThrow(/ToastProvider/);
    spy.mockRestore();
  });
});
