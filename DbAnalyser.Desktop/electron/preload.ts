import { contextBridge, ipcRenderer } from 'electron';

contextBridge.exposeInMainWorld('electronAPI', {
  apiPort: 5174,
  apiToken: ipcRenderer.sendSync('get-api-token') as string,
  log: {
    info: (...args: unknown[]) => ipcRenderer.send('log-message', 'info', ...args),
    warn: (...args: unknown[]) => ipcRenderer.send('log-message', 'warn', ...args),
    error: (...args: unknown[]) => ipcRenderer.send('log-message', 'error', ...args),
  },
  encrypt: (plaintext: string): Promise<string | null> =>
    ipcRenderer.invoke('safe-storage-encrypt', plaintext),
  decrypt: (cipherBase64: string): Promise<string | null> =>
    ipcRenderer.invoke('safe-storage-decrypt', cipherBase64),
  saveFile: (jsonContent: string, defaultName: string): Promise<string | null> =>
    ipcRenderer.invoke('dialog-save-file', jsonContent, defaultName),
  openFile: (): Promise<{ filePath: string; content: string } | null> =>
    ipcRenderer.invoke('dialog-open-file'),
  aiChat: (config: unknown, systemPrompt: string, messages: unknown) =>
    ipcRenderer.invoke('ai-chat', config, systemPrompt, messages),
  aiStop: () => ipcRenderer.invoke('ai-stop'),
  onAiChunk: (callback: (chunk: { text?: string; done?: boolean; error?: string }) => void) => {
    const handler = (_event: Electron.IpcRendererEvent, chunk: { text?: string; done?: boolean; error?: string }) =>
      callback(chunk);
    ipcRenderer.on('ai-chunk', handler);
    return () => { ipcRenderer.removeListener('ai-chunk', handler); };
  },
  aiGetConfig: () => ipcRenderer.invoke('ai-get-config'),
  aiSaveConfig: (config: unknown) => ipcRenderer.invoke('ai-save-config', config),
});
