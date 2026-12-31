import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/client';
import { a11yViolations } from '../test/a11y';
import {
  Alert, Badge, Button, Card, EmptyState, ErrorState, errorKind, IconButton, Input, NoResults, PasswordInput, RadioGroup, SearchInput, Select, Skeleton,
  Spinner, StatusBadge, Switch, Tabs, Textarea, Tooltip,
} from './ds';

describe('Button', () => {
  it('renders the variant classes used by existing pages', () => {
    render(<><Button variant="primary">Save</Button><Button variant="outline" size="sm">Edit</Button><Button>Plain</Button></>);
    expect(screen.getByRole('button', { name: 'Save' })).toHaveClass('btn', 'primary');
    expect(screen.getByRole('button', { name: 'Edit' })).toHaveClass('btn', 'outline', 'sm');
    expect(screen.getByRole('button', { name: 'Plain' }).className).toBe('btn');
  });

  it('calls onClick and is a non-submitting button by default', async () => {
    const onClick = vi.fn();
    render(<form onSubmit={() => { throw new Error('submitted'); }}><Button onClick={onClick}>Run</Button></form>);
    await userEvent.click(screen.getByRole('button', { name: 'Run' }));
    expect(onClick).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('button')).toHaveAttribute('type', 'button');
  });

  it('does not fire while disabled or loading, and announces loading as busy', async () => {
    const onClick = vi.fn();
    render(<><Button disabled onClick={onClick}>Off</Button><Button loading onClick={onClick}>Saving</Button></>);
    await userEvent.click(screen.getByRole('button', { name: 'Off' }));
    await userEvent.click(screen.getByRole('button', { name: /Saving/ }));
    expect(onClick).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: /Saving/ })).toHaveAttribute('aria-busy', 'true');
    expect(screen.getByRole('button', { name: /Saving/ })).toBeDisabled();
  });

  it('gives icon buttons an accessible name', async () => {
    const { container } = render(<IconButton icon="gear" label="Settings" />);
    expect(screen.getByRole('button', { name: 'Settings' })).toHaveClass('icon-btn');
    expect(await a11yViolations(container)).toEqual([]);
  });
});

describe('Status components', () => {
  it.each([['success', 'Healthy'], ['warning', 'Warning'], ['critical', 'Critical'], ['info', 'Information'], ['pending', 'Pending'], ['disabled', 'Disabled'], ['unknown', 'Unknown']] as const)(
    'shows a text label for %s (not colour alone)', (status, label) => {
      render(<StatusBadge status={status} />);
      expect(screen.getByText(label)).toHaveAttribute('data-status', status);
    });

  it('lets a page supply its own label', () => {
    render(<StatusBadge status="critical">Offline 3 d</StatusBadge>);
    expect(screen.getByText('Offline 3 d')).toHaveClass('pill', 'crit');
  });

  it('renders badges and alerts with the right roles', () => {
    render(<><Badge tone="crit" count label="12 alerts">12</Badge><Alert tone="crit" title="Backup failed">Check the destination.</Alert><Alert tone="info">Note</Alert></>);
    expect(screen.getByLabelText('12 alerts')).toHaveClass('zq-badge', 'crit', 'count');
    expect(screen.getByRole('alert')).toHaveTextContent('Backup failed');
    expect(screen.getByRole('status')).toHaveTextContent('Note');
  });
});

describe('Form controls', () => {
  it('marks invalid inputs for assistive technology', () => {
    render(<><Input aria-label="Serial" invalid /><Textarea aria-label="Notes" invalid /><Input aria-label="Name" /></>);
    expect(screen.getByLabelText('Serial')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('Serial')).toHaveClass('in', 'err');
    expect(screen.getByLabelText('Notes')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('Name')).not.toHaveAttribute('aria-invalid');
  });

  it('supports read-only and disabled states', () => {
    render(<><Input aria-label="Ro" readOnly value="x" /><Input aria-label="Off" disabled /></>);
    expect(screen.getByLabelText('Ro')).toHaveAttribute('readonly');
    expect(screen.getByLabelText('Off')).toBeDisabled();
  });

  it('clears the search box with Escape', async () => {
    function S() { const [v, setV] = useState('abc'); return <SearchInput value={v} onChange={setV} label="Search devices" />; }
    render(<S />);
    const box = screen.getByRole('searchbox', { name: 'Search devices' });
    expect(box).toHaveValue('abc');
    await userEvent.type(box, '{Escape}');
    expect(box).toHaveValue('');
  });

  it('shows and hides a password without changing its value', async () => {
    const { container } = render(<PasswordInput aria-label="Password" defaultValue="example" />);
    const box = container.querySelector('input')!;
    expect(box).toHaveAttribute('type', 'password');
    await userEvent.click(screen.getByRole('button', { name: 'Show password' }));
    expect(box).toHaveAttribute('type', 'text');
    expect(box).toHaveValue('example');
    expect(screen.getByRole('button', { name: 'Hide password' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('selects, radio groups and switches report changes', async () => {
    const onSel = vi.fn(), onRadio = vi.fn(), onSwitch = vi.fn();
    const { container } = render(<>
      <label>Schedule<Select value="a" onChange={(e) => onSel(e.target.value)} options={[{ value: 'a', label: 'Daily' }, { value: 'b', label: 'Weekly' }]} /></label>
      <RadioGroup legend="Method" name="m" value="agent" onChange={onRadio} options={[{ value: 'agent', label: 'Agent' }, { value: 'ssh', label: 'SSH' }]} />
      <Switch checked={false} onChange={onSwitch}>Automatic updates</Switch>
    </>);
    await userEvent.selectOptions(screen.getByLabelText('Schedule'), 'b');
    await userEvent.click(screen.getByRole('radio', { name: 'SSH' }));
    await userEvent.click(screen.getByRole('switch', { name: 'Automatic updates' }));
    expect(onSel).toHaveBeenCalledWith('b');
    expect(onRadio).toHaveBeenCalledWith('ssh');
    expect(onSwitch).toHaveBeenCalledWith(true);
    expect(screen.getByRole('group', { name: 'Method' })).toBeInTheDocument();
    expect(await a11yViolations(container)).toEqual([]);
  });
});

describe('Tabs', () => {
  const tabs = [{ id: 'a', label: 'Overview' }, { id: 'b', label: 'Hardware', count: 3 }, { id: 'c', label: 'History', disabled: true }, { id: 'd', label: 'Software' }];
  function T() { const [v, setV] = useState('a'); return <Tabs label="Device" tabs={tabs} value={v} onChange={setV} />; }

  it('follows the ARIA tabs pattern', () => {
    render(<T />);
    expect(screen.getByRole('tablist', { name: 'Device' })).toHaveClass('tabs');
    expect(screen.getByRole('tab', { name: 'Overview' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: 'Overview' })).toHaveClass('on');
    expect(screen.getByRole('tab', { name: /Hardware/ })).toHaveAttribute('tabindex', '-1');
  });

  it('points tabs at their panels only when panels exist', () => {
    const { unmount } = render(<Tabs label="A" tabs={tabs} value="a" onChange={() => undefined} />);
    expect(screen.getByRole('tab', { name: 'Overview' })).not.toHaveAttribute('aria-controls');
    unmount();
    render(<Tabs label="B" idPrefix="dev" tabs={tabs} value="a" onChange={() => undefined} />);
    expect(screen.getByRole('tab', { name: 'Overview' })).toHaveAttribute('aria-controls', 'dev-panel-a');
  });

  it('moves with arrow keys, skipping disabled tabs', async () => {
    render(<T />);
    screen.getByRole('tab', { name: 'Overview' }).focus();
    await userEvent.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: /Hardware/ })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: /Hardware/ })).toHaveFocus();
    await userEvent.keyboard('{ArrowRight}');
    expect(screen.getByRole('tab', { name: 'Software' })).toHaveAttribute('aria-selected', 'true');
    await userEvent.keyboard('{Home}');
    expect(screen.getByRole('tab', { name: 'Overview' })).toHaveAttribute('aria-selected', 'true');
  });
});

describe('Loading, empty and error states', () => {
  it('announces spinners unless they are decoration', () => {
    const { container } = render(<><Spinner label="Loading devices" /><Spinner label={null} /><Skeleton lines={2} /></>);
    expect(screen.getByRole('status', { name: 'Loading devices' })).toBeInTheDocument();
    expect(container.querySelectorAll('.zq-spinner[aria-hidden="true"]')).toHaveLength(1);
    expect(container.querySelectorAll('.zq-skel')).toHaveLength(2);
  });

  it('shows empty states with their action', async () => {
    const onClear = vi.fn();
    render(<><EmptyState title="No devices yet">Run a scan.</EmptyState><NoResults query="pc-1" onClear={onClear} /></>);
    expect(screen.getByRole('heading', { name: 'No devices yet' })).toBeInTheDocument();
    expect(screen.getByText(/pc-1/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Clear search' }));
    expect(onClear).toHaveBeenCalled();
  });

  it('classifies errors without reading their details', () => {
    expect(errorKind(new ApiError(403, 'x'))).toBe('permission');
    expect(errorKind(new ApiError(401, 'x'))).toBe('permission');
    expect(errorKind(new ApiError(404, 'x'))).toBe('notfound');
    expect(errorKind(new ApiError(503, 'x'))).toBe('server');
    expect(errorKind(new ApiError(400, 'x'))).toBe('request');
    expect(errorKind(new TypeError('Failed to fetch'))).toBe('network');
  });

  it('never shows server error details', () => {
    render(<ErrorState error={new ApiError(500, 'NpgsqlException: relation zentriq.assets at line 42')} />);
    expect(screen.getByText('Something went wrong')).toBeInTheDocument();
    expect(screen.queryByText(/Npgsql/)).toBeNull();
  });

  it('shows the API title for rejected requests and offers a retry', async () => {
    const retry = vi.fn();
    render(<ErrorState error={new ApiError(400, 'The address range is not valid.')} onRetry={retry} />);
    expect(screen.getByText('The address range is not valid.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Try again/ }));
    expect(retry).toHaveBeenCalled();
  });

  it('explains network and permission errors in plain words', () => {
    render(<><ErrorState error={new TypeError('Failed to fetch')} /><ErrorState compact error={new ApiError(403, 'Forbidden')} /></>);
    expect(screen.getByText('Cannot reach the Zentriq server')).toBeInTheDocument();
    expect(screen.getByText('You do not have access')).toBeInTheDocument();
  });
});

describe('Cards and tooltips', () => {
  it('labels a card region by its title', () => {
    render(<Card title="Patch compliance" variant="warning" actions={<Button>More</Button>}>Body</Card>);
    expect(screen.getByRole('region', { name: 'Patch compliance' })).toHaveClass('zq-card', 'warning');
  });

  it('shows the tooltip on focus and links it to the trigger', () => {
    render(<Tooltip content="Last seen 2 min ago"><button type="button">Info</button></Tooltip>);
    const btn = screen.getByRole('button', { name: 'Info' });
    const tip = screen.getByRole('tooltip', { hidden: true });
    expect(tip).not.toBeVisible();
    act(() => { btn.focus(); });
    expect(tip).toBeVisible();
    expect(btn).toHaveAttribute('aria-describedby', tip.id);
    act(() => { fireEvent.keyDown(btn, { key: 'Escape' }); });
    expect(tip).not.toBeVisible();
  });
});

describe('Theme', () => {
  it('renders the same markup in both themes (styles come from tokens only)', () => {
    const view = () => render(<><Button variant="primary">Save</Button><StatusBadge status="warning" /></>).container.innerHTML;
    document.documentElement.dataset.theme = 'light';
    const lightHtml = view();
    document.documentElement.dataset.theme = 'dark';
    const darkHtml = view();
    expect(darkHtml).toBe(lightHtml);
    expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  });
});
