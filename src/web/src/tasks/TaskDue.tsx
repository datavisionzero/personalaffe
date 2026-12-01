import { todayHere } from "./today";

// Use the browser's locale for the label, and the same calendar for reading
// and formatting the API's date-only values. DST never alters a day's length here.
const shortDate = new Intl.DateTimeFormat(undefined, {
  weekday: "short", month: "short", day: "numeric", timeZone: "UTC",
});
const datedYear = new Intl.DateTimeFormat(undefined, {
  day: "numeric", month: "short", year: "numeric", timeZone: "UTC",
});

export function TaskDue({ day, today = todayHere(), completed = false }: {
  day: string;
  today?: string;
  completed?: boolean;
}) {
  const date = Date.parse(day);
  const overdue = !completed && day < today;
  const format = day.slice(0, 4) === today.slice(0, 4) ? shortDate : datedYear;
  let label = format.format(date);
  if (overdue) {
    const days = (Date.parse(today) - date) / 86_400_000;
    label = `${days} ${days === 1 ? "day" : "days"} overdue`;
  } else if (!completed && day === today) {
    label = "Today";
  }

  return (
    <time
      dateTime={day}
      title={day}
      className={`text-xs ${overdue ? "font-medium text-destructive" : "text-muted-foreground"}`}
    >
      {label}
    </time>
  );
}
