import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/client';
import { Router } from '../app/router';
import { a11yViolations } from '../test/a11y';
import { Field } from './Form';
import { DataTable, ErrorBox, Loading, Pill, statusTone, type Column } from './ui';

interface R { id: string; name: string; n: number }
const rows: R[] = [{ id: '1', name: 'Alpha', n: 3 }, { id: '2', name: 'Beta', n: 12 }];
const cols: Column<R>[] = [{ key: 'name', label: 'Name', sortable: true, render: (r) => r.name }, { key: 'n', label: 'Count', align: 'right', render: (r) => r.n }];

describe('DataTable (existing interface)', () => {
  it('renders rows, the empty text and clickable rows as before', async () => {
    const onRow = vi.fn();
    const { rerender } = render(<DataTable columns={cols} rows={rows} onRow={onRow} />);
    expect(screen.getAllByRole('row')).toHaveLength(3);
    await userEvent.click(screen.getByText('Beta'));
    expect(onRow).toHaveBeenCalledWith(rows[1]);
    rerender(<DataTable columns={cols} rows={[]} empty="No devices." />);
    expect(screen.getByText('No devices.')).toBeInTheDocument();
  });

  it('keeps the column filters of build 170', () => {
    render(<DataTable columns={cols} rows={rows} />);
    expect(screen.getByRole('button', { name: 'Filter by Name' })).toBeInTheDocument();
  });

  it('aligns cells and marks the selected row', () => {
    render(<DataTable columns={cols} rows={rows} selected={(r) => r.id === '2'} />);
    const beta = screen.getByText('Beta').closest('tr')!;
    expect(beta).toHaveAttribute('aria-selected', 'true');
    expect(beta).toHaveClass('selrow');
    expect(within(beta).getByText('12')).toHaveClass('right');
  });

  it('shows the sort state and reports header clicks', async () => {
    const onSort = vi.fn();
    render(<DataTable columns={cols} rows={rows} sort={{ key: 'name', dir: 'desc' }} onSort={onSort} filters={false} />);
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute('aria-sort', 'descending');
    await userEvent.click(screen.getByRole('button', { name: 'Sort by Name' }));
    expect(onSort).toHaveBeenCalledWith('name');
  });

  it('shows loading skeletons, then errors with a retry', async () => {
    const retry = vi.fn();
    const { container, rerender } = render(<DataTable columns={cols} rows={[]} loading />);
    expect(container.querySelectorAll('tr.t-loading')).toHaveLength(5);
    rerender(<DataTable columns={cols} rows={[]} error={new ApiError(400, 'Bad filter.')} onRetry={retry} />);
    expect(screen.getByRole('alert')).toHaveTextContent('Bad filter.');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(retry).toHaveBeenCalled();
  });

  it('has no detectable accessibility violations', async () => {
    const { container } = render(<DataTable columns={cols} rows={rows} />);
    expect(await a11yViolations(container)).toEqual([]);
  });
});

describe('Existing status and feedback components', () => {
  it('keeps statusTone mappings', () => {
    expect(statusTone('Succeeded')).toBe('ok');
    expect(statusTone('running')).toBe('info');
    expect(statusTone('failed')).toBe('crit');
    expect(statusTone('stale')).toBe('warn');
    expect(statusTone('whatever')).toBe('');
  });

  it('renders the new pill tones', () => {
    render(<><Pill tone="pending">Queued</Pill><Pill tone="unknown">Not reported</Pill></>);
    expect(screen.getByText('Queued')).toHaveClass('pill', 'pending');
    expect(screen.getByText('Not reported')).toHaveClass('pill', 'unknown');
  });

  it('announces Loading with its text', () => {
    render(<Loading what="Loading devices" />);
    expect(screen.getByRole('status')).toHaveTextContent('Loading devices…');
  });

  it('explains unreachable servers and keeps the licence message', () => {
    const { rerender } = render(<ErrorBox error={new TypeError('Failed to fetch')} />);
    expect(screen.getByText(/Cannot reach the Zentriq server/)).toBeInTheDocument();
    rerender(<ErrorBox error={new ApiError(403, 'Forbidden')} />);
    expect(screen.getByText(/not covered by the current license/)).toBeInTheDocument();
    rerender(<ErrorBox error={null} />);
    expect(screen.queryByText(/license/)).toBeNull();
  });
});

describe('Field', () => {
  it('shows the hint, or the error in its place', () => {
    const { rerender } = render(<Field label="Name" hint="Shown in lists." required><input /></Field>);
    expect(screen.getByText('Shown in lists.')).toBeInTheDocument();
    expect(screen.getByLabelText(/Name/)).toBeInTheDocument();
    expect(screen.getByText('(required)')).toHaveClass('sr-only');
    rerender(<Field label="Name" hint="Shown in lists." error="Enter a name."><input /></Field>);
    expect(screen.getByRole('alert')).toHaveTextContent('Enter a name.');
    expect(screen.queryByText('Shown in lists.')).toBeNull();
  });
});

describe('Page header', () => {
  it('still renders inside the router', async () => {
    const { PageHead } = await import('./ui');
    render(<Router><PageHead title="Devices" /></Router>);
    expect(screen.getByRole('heading', { level: 1, name: 'Devices' })).toBeInTheDocument();
  });
});
