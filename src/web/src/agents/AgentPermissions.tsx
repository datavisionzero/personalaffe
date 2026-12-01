import type { Schemas } from "@/api/client";
import { Field, selectClass } from "@/shared/Form";

type Granted = Schemas["Permissions"];
type Permission = Schemas["Permission"];

const applications = ["scratchpad", "knowledge", "tasks", "files", "bookmarks", "long_term_memory"] as const;

export function AgentPermissions({
  permissions,
  onChange,
}: {
  permissions: Granted;
  onChange: (permissions: Granted) => void;
}) {
  return (
    <div className="grid gap-3 sm:grid-cols-2">
      {applications.map((application) => (
        <Field key={application} label={application === "long_term_memory" ? "Long Term Memory" : application}>
          <select
            name={application}
            className={selectClass}
            aria-label={application === "long_term_memory" ? "Long Term Memory" : application}
            value={permissions[application] ?? "none"}
            onChange={(event) =>
              onChange({ ...permissions, [application]: event.target.value as Permission })
            }
          >
            <option value="none">no access</option>
            <option value="read">read</option>
            <option value="read_write">read and write</option>
          </select>
        </Field>
      ))}
    </div>
  );
}
