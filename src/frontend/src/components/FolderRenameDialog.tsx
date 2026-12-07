import { useEffect, useRef, useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { ApiError, renameEventFolder, UnauthorizedError } from '../api/archiveApi';
import styles from './FolderRenameDialog.module.css';

const umlauts: Record<string, string> = { ä: 'ae', ö: 'oe', ü: 'ue', Ä: 'Ae', Ö: 'Oe', Ü: 'Ue' };
const datePrefix = /^([A-Z])[-_.\s]([0-9]{4})(?:[-_.\s]([0-9]{2})(?:[-_.\s]([0-9]{2}))?)?([-_.\s]|$)/;

function suggestName(name: string): string {
  return name
    .replace(datePrefix, (_, club, year, month, day, separator) => {
      const date = [year, month, day].filter(Boolean).join('-');
      return `${club}_${date}${separator ? '_' : ''}`;
    })
    .replace(/\s/g, '_')
    .replace(/[äöüÄÖÜ]/g, letter => umlauts[letter]);
}

interface FolderRenameDialogProps {
  name: string;
  path: string;
  onClose: () => void;
  onRenamed: (oldPath: string, newPath: string) => void;
}

export function FolderRenameDialog({ name, path, onClose, onRenamed }: FolderRenameDialogProps) {
  const [newName, setNewName] = useState(() => suggestName(name));
  const dialogRef = useRef<HTMLDialogElement>(null);
  const rename = useMutation({
    mutationFn: (targetName: string) => renameEventFolder(path, targetName),
    onSuccess: (result) => {
      onRenamed(path, result.path);
      onClose();
    },
  });

  useEffect(() => {
    const dialog = dialogRef.current!;
    dialog.showModal();
    return () => dialog.close();
  }, []);

  const canSubmit = !rename.isPending && newName.trim().length > 0 && newName !== name;
  const error = rename.error instanceof UnauthorizedError
    ? 'Die Anmeldung ist abgelaufen. Bitte erneut anmelden.'
    : rename.error instanceof ApiError
      ? rename.error.message
      : 'Der Server konnte nicht erreicht werden. Bitte das Archiv neu laden.';

  return (
    <dialog
      ref={dialogRef}
      className={styles.dialog}
      aria-labelledby="folder-rename-title"
      aria-describedby="folder-rename-hint"
      onCancel={(event) => {
        event.preventDefault();
        if (!rename.isPending) onClose();
      }}
    >
      <form onSubmit={(event) => {
        event.preventDefault();
        if (canSubmit) rename.mutate(newName);
      }}>
        <h2 id="folder-rename-title">Ordner umbenennen</h2>
        <p>Bisheriger Name: <strong>{name}</strong></p>
        <label htmlFor="folder-new-name">Neuer Ordnername</label>
        <input
          id="folder-new-name"
          value={newName}
          autoFocus
          required
          readOnly={rename.isPending}
          onChange={(event) => {
            setNewName(event.target.value);
            if (rename.isError) rename.reset();
          }}
        />
        <p id="folder-rename-hint">
          Die Dateien bleiben unverändert. Unter dem neuen Ordnernamen können ihre Namen als ungültig angezeigt werden.
        </p>
        {rename.isError && <p className={styles.error} role="alert">{error}</p>}
        <div className={styles.actions}>
          <button type="button" disabled={rename.isPending} onClick={onClose}>Abbrechen</button>
          <button type="submit" disabled={!canSubmit}>{rename.isPending ? 'Wird umbenannt…' : 'Umbenennen'}</button>
        </div>
      </form>
    </dialog>
  );
}
