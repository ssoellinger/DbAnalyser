import { Component, type ErrorInfo, type ReactNode } from 'react';

interface Props {
  children: ReactNode;
  /** The error is forgotten when this changes, for example when another page is opened. */
  resetKey?: string;
}

/** Shows what went wrong in place of a page that crashed. Without it the whole window would be empty. */
export class ErrorBoundary extends Component<Props, { error: Error | null }> {
  state = { error: null as Error | null };

  static getDerivedStateFromError(error: unknown) {
    return { error: error instanceof Error ? error : new Error(String(error)) };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    window.electronAPI?.log.error('Page crashed:', error.stack ?? error.message, info.componentStack ?? '');
  }

  componentDidUpdate(previous: Props) {
    if (this.state.error && previous.resetKey !== this.props.resetKey) this.setState({ error: null });
  }

  render() {
    if (!this.state.error) return this.props.children;
    return (
      <div className="flex flex-col items-center justify-center gap-3 py-20 px-6 text-center" role="alert">
        <p className="text-sm font-medium text-text-primary">This page could not be shown.</p>
        <p className="text-xs text-text-muted max-w-lg break-words">{this.state.error.message}</p>
        <button
          onClick={() => this.setState({ error: null })}
          className="px-4 py-1.5 rounded bg-accent text-bg-primary text-xs font-medium hover:bg-accent-hover transition-colors"
        >
          Try again
        </button>
      </div>
    );
  }
}
