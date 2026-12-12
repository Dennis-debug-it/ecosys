import { useRef, useState } from "react";
import { api, download } from "../api/client";
import { useAction, useCompanyPath, useCompanyQuery } from "../api/hooks";
import { Permission, useSession } from "../auth/session";
import { dateTime } from "../lib/format";
import { Button, Card, ErrorMessage, Input, QueryState } from "./ui";

export type AttachmentTarget =
  | "journals"
  | "documents"
  | "settlements"
  | "cashbook-entries"
  | "parties"
  | "bank-reconciliations"
  | "fixed-assets"
  | "expense-claims"
  | "budgets";

export interface Attachment {
  id: string;
  entityType: string;
  entityId: string;
  fileName: string;
  contentType: string;
  size: number;
  sha256: string;
  uploadedBy: string;
  uploadedAt: string;
  removedBy: string | null;
  removedAt: string | null;
  removalReason: string | null;
  /** When the file was deleted after the retention period; the record stays. */
  purgedAt: string | null;
}

function size(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(0)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

/** Supporting documents for a record: upload, download, and removal with a reason (removed files stay in the audit trail). */
export function Attachments({ entityType, entityId, title = "Attachments" }: { entityType: AttachmentTarget; entityId: string; title?: string }) {
  const path = useCompanyPath();
  const { can } = useSession();
  const file = useRef<HTMLInputElement>(null);
  const [removing, setRemoving] = useState<{ id: string; reason: string } | null>(null);
  const [downloadError, setDownloadError] = useState<unknown>(null);
  const list = useCompanyQuery<Attachment[]>("attachments", "/attachments", { entityType, entityId });
  const upload = useAction((f: File) => {
    const form = new FormData();
    form.append("entityType", entityType);
    form.append("entityId", entityId);
    form.append("file", f);
    return api.post<Attachment>(path("/attachments"), form);
  });
  const remove = useAction(
    ({ id, reason }: { id: string; reason: string }) => api.post<Attachment>(path(`/attachments/${id}/remove`), { reason }),
    () => setRemoving(null),
  );
  const manage = can(Permission.AttachmentsManage);

  return (
    <Card
      title={title}
      actions={
        manage && (
          <>
            <input
              ref={file}
              type="file"
              className="hidden"
              aria-label="Attach a file"
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) upload.mutate(f);
                e.target.value = "";
              }}
            />
            <Button variant="secondary" busy={upload.isPending} onClick={() => file.current?.click()}>
              Attach file
            </Button>
          </>
        )
      }
    >
      <ErrorMessage error={upload.error ?? remove.error ?? downloadError} />
      <QueryState query={list}>
        {(items) =>
          items.length === 0 ? (
            <p className="text-sm text-slate-500">No files attached. PDFs, images, Excel, Word, CSV and text files up to 10 MB.</p>
          ) : (
            <ul className="divide-y divide-slate-100 text-sm">
              {items.map((a) => (
                <li key={a.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
                  <div>
                    <button
                      type="button"
                      className="font-medium text-brand-700 hover:underline"
                      onClick={() => {
                        setDownloadError(null);
                        download(path(`/attachments/${a.id}/content`), undefined, a.fileName).catch(setDownloadError);
                      }}
                    >
                      {a.fileName}
                    </button>
                    <p className="text-xs text-slate-500">
                      {size(a.size)} · {a.uploadedBy} · {dateTime(a.uploadedAt)}
                    </p>
                  </div>
                  {manage &&
                    (removing?.id === a.id ? (
                      <form
                        className="flex gap-2"
                        onSubmit={(e) => {
                          e.preventDefault();
                          remove.mutate(removing);
                        }}
                      >
                        <Input
                          aria-label="Reason for removing"
                          placeholder="Reason"
                          value={removing.reason}
                          onChange={(e) => setRemoving({ ...removing, reason: e.target.value })}
                          required
                        />
                        <Button type="submit" variant="danger" busy={remove.isPending}>
                          Remove
                        </Button>
                        <Button variant="ghost" onClick={() => setRemoving(null)}>
                          Cancel
                        </Button>
                      </form>
                    ) : (
                      <Button variant="ghost" onClick={() => setRemoving({ id: a.id, reason: "" })}>
                        Remove
                      </Button>
                    ))}
                </li>
              ))}
            </ul>
          )
        }
      </QueryState>
    </Card>
  );
}
