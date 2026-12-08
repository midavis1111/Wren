import { useEffect, useState } from 'react';
import { readDiff, readDiffFile, type DiffFiles, type DiffLines } from './opsApi';

/** What Wren says when a list or a file goes past what it sends. */
export const TOO_BIG = 'Too big to show here, see it in Code';

type Loaded<T> = 'reading' | 'failed' | T;

/**
 * The open card's middle while Show the diff is on (#47): the session's changed files (path, green +n, red −n), and a
 * tapped file's lines in monospace with ‹ Files to go back. Read by session id; read again each time it opens.
 */
export function DiffPane({ sessionId }: { sessionId: string }) {
  const [files, setFiles] = useState<Loaded<DiffFiles>>('reading');
  const [attempt, setAttempt] = useState(0);
  const [opened, setOpened] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    setFiles('reading');
    void readDiff(sessionId).then((read) => {
      if (live) setFiles(read ?? 'failed');
    });
    return () => {
      live = false;
    };
  }, [sessionId, attempt]);

  if (opened !== null) return <FileLines sessionId={sessionId} path={opened} onBack={() => setOpened(null)} />;

  return (
    <div className="ops-diff" aria-label="The diff" role="region">
      {files === 'reading' && <p className="ops-diff-note">Reading the diff…</p>}
      {files === 'failed' && (
        <p className="ops-diff-note">
          Couldn’t read the diff.{' '}
          <button type="button" className="ops-diff-button" onClick={() => setAttempt((count) => count + 1)}>
            Try again
          </button>
        </p>
      )}
      {typeof files === 'object' && files.status === 'noDiff' && <p className="ops-diff-note">No diff</p>}
      {typeof files === 'object' && files.status === 'ok' && files.files.length === 0 && <p className="ops-diff-note">No changes.</p>}
      {typeof files === 'object' && files.status === 'ok' && files.files.length > 0 && (
        <ul className="ops-diff-files" aria-label="Changed files">
          {files.files.map((file) => (
            <li key={file.path}>
              <button type="button" className="ops-diff-file" onClick={() => setOpened(file.path)}>
                <span className="ops-diff-path">{file.path}</span>
                {file.untracked && <span className="ops-diff-tag">new</span>}
                {file.binary ? (
                  <span className="ops-diff-tag">binary</span>
                ) : file.tooBig ? (
                  <span className="ops-diff-tag">too big</span>
                ) : (
                  <>
                    <span className="ops-diff-added">+{file.added}</span>
                    <span className="ops-diff-removed">−{file.removed}</span>
                  </>
                )}
              </button>
            </li>
          ))}
        </ul>
      )}
      {typeof files === 'object' && files.tooBig && <p className="ops-diff-note">{TOO_BIG}</p>}
    </div>
  );
}

/** One file's changed lines, wrapped, each marked by what git says it is. */
function FileLines({ sessionId, path, onBack }: { sessionId: string; path: string; onBack: () => void }) {
  const [lines, setLines] = useState<Loaded<DiffLines | 'gone'>>('reading');
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let live = true;
    setLines('reading');
    void readDiffFile(sessionId, path).then((read) => {
      if (live) setLines(read ?? 'failed');
    });
    return () => {
      live = false;
    };
  }, [sessionId, path, attempt]);

  return (
    <div className="ops-diff" role="region" aria-label={`Lines of ${path}`}>
      <div className="ops-diff-head">
        <button type="button" className="ops-diff-button" onClick={onBack}>
          ‹ Files
        </button>
        <span className="ops-diff-path">{path}</span>
      </div>
      {lines === 'reading' && <p className="ops-diff-note">Reading the lines…</p>}
      {lines === 'failed' && (
        <p className="ops-diff-note">
          Couldn’t read the lines.{' '}
          <button type="button" className="ops-diff-button" onClick={() => setAttempt((count) => count + 1)}>
            Try again
          </button>
        </p>
      )}
      {lines === 'gone' && <p className="ops-diff-note">No longer in the diff.</p>}
      {typeof lines === 'object' && lines.binary && <p className="ops-diff-note">A binary file: no lines to show.</p>}
      {typeof lines === 'object' && !lines.binary && lines.lines.length === 0 && <p className="ops-diff-note">No line changes.</p>}
      {typeof lines === 'object' && !lines.binary && lines.lines.length > 0 && (
        <div className="ops-diff-lines">
          {lines.lines.map((line, index) => (
            <div key={index} className="ops-diff-line" data-kind={kindOf(line)}>
              {line}
            </div>
          ))}
        </div>
      )}
      {typeof lines === 'object' && lines.tooBig && <p className="ops-diff-note">{TOO_BIG}</p>}
    </div>
  );
}

function kindOf(line: string): 'hunk' | 'added' | 'removed' | 'context' {
  if (line.startsWith('@@')) return 'hunk';
  if (line.startsWith('+')) return 'added';
  if (line.startsWith('-')) return 'removed';
  return 'context';
}
