import { Component, type ErrorInfo, type ReactNode } from 'react';
import { Button, EmptyState } from './ds';

/**
 * Keeps an error inside the page that caused it: the navigation stays usable, and opening another page (`resetKey`)
 * clears it. Shows no technical detail; the browser console has it.
 */
export class PageBoundary extends Component<{ resetKey?: string; children: ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() { return { failed: true }; }
  componentDidCatch(error: Error, info: ErrorInfo) { console.error(error, info.componentStack); }
  componentDidUpdate(prev: { resetKey?: string }) { if (this.state.failed && prev.resetKey !== this.props.resetKey) this.setState({ failed: false }); }
  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <EmptyState icon="alert" tone="crit" title="This page could not be opened" actions={<Button icon="retry" onClick={() => window.location.reload()}>Reload</Button>}>
        Check the connection to the Zentriq server and reload. Your data is not affected.
      </EmptyState>
    );
  }
}
