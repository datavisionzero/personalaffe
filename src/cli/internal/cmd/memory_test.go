package cmd_test

import (
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/datavisionzero/personalaffe/src/cli/internal/config"
	"github.com/datavisionzero/personalaffe/src/cli/internal/exit"
)

const memoryID = "0199f0c4-0000-7000-8000-000000000033"
const memoryInput = `"key":"infra/backup","title":"Sicherung","body":"Täglich sichern.\n30 Tage behalten.","tags":["backup"],"sources":["chat/123, 2026-09-20"]`
const memoryRecord = `{` + memoryInput + `,"id":"` + memoryID + `","created_at":"2026-09-20T08:00:00Z","updated_at":"2026-09-20T08:00:00Z"}`
const memoryStats = `{"allocated_bytes":65536,"active_count":1,"active_content_bytes":40,"trash_count":2,"trash_content_bytes":81,"largest":[{"id":"` + memoryID + `","title":"Sicherung","content_bytes":40}]}`

func TestMemoryCaptureFromFileAndReplayFromStdin(t *testing.T) {
	writes := 0
	instance := serving(t, "9.9.9", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != "POST" || r.URL.Path != "/api/memory" {
			t.Errorf("unexpected memory write %s %s", r.Method, r.URL)
		}
		var draft struct {
			Key, Title, Body string
			Tags, Sources    []string
		}
		if err := json.NewDecoder(r.Body).Decode(&draft); err != nil {
			t.Error(err)
		}
		if draft.Key != "infra/backup" || draft.Body != "Täglich sichern.\n30 Tage behalten." || len(draft.Sources) != 1 || len(draft.Tags) != 1 {
			t.Errorf("wrong memory record: %#v", draft)
		}
		w.Header().Set("Content-Type", "application/json")
		if writes == 0 {
			w.WriteHeader(http.StatusCreated)
		}
		writes++
		fmt.Fprint(w, memoryRecord)
	})
	env := environment(t, map[string]string{config.EnvURL: instance.URL, config.EnvToken: secret})
	path := filepath.Join(t.TempDir(), "entry.json")
	if err := os.WriteFile(path, []byte("{"+memoryInput+"}"), 0600); err != nil {
		t.Fatal(err)
	}
	for _, source := range []string{path, "-"} {
		got := runWith(t, strings.NewReader("{"+memoryInput+"}"), env, "memory", "add", "--file", source)
		if got.code != exit.OK || strings.TrimSpace(got.stdout) != memoryID {
			t.Fatalf("capture from %s: %#v", source, got)
		}
	}
}

func TestMemorySearchAndReadByID(t *testing.T) {
	instance := serving(t, "9.9.9", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		switch r.URL.Path {
		case "/api/memory":
			if got := r.URL.Query(); got.Get("q") != "30 tage" || got.Get("key") != "infra/backup" || got.Get("tag") != "backup" || got.Get("limit") != "1" || got.Get("offset") != "2" {
				t.Errorf("wrong search parameters: %v", got)
			}
			fmt.Fprintf(w, `{"items":[{"id":%q,"key":"infra/backup","title":"Sicherung","snippet":"30 Tage behalten.","updated_at":"2026-09-20T08:00:00Z"}],"has_more":true}`, memoryID)
		case "/api/memory/" + memoryID:
			fmt.Fprint(w, memoryRecord)
		default:
			t.Errorf("unexpected read %s", r.URL)
		}
	})
	env := environment(t, map[string]string{config.EnvURL: instance.URL, config.EnvToken: secret})
	search := run(t, env, "memory", "search", "30", "tage", "--key", "infra/backup", "--tag", "backup", "--limit", "1", "--offset", "2")
	if search.code != exit.OK || !strings.Contains(search.stdout, memoryID+"\tinfra/backup\tSicherung\t30 Tage behalten.") || !strings.Contains(search.stderr, "--offset 3") {
		t.Fatalf("unexpected search output: %#v", search)
	}
	show := run(t, env, "memory", "show", memoryID)
	if show.code != exit.OK || show.stdout != "Täglich sichern.\n30 Tage behalten." {
		t.Fatalf("unexpected read: %#v", show)
	}
	record := run(t, env, "memory", "show", memoryID, "--json")
	if record.code != exit.OK || !strings.Contains(record.stdout, "chat/123, 2026-09-20") || !strings.Contains(record.stdout, "updated_at") {
		t.Fatalf("missing source or version: %#v", record)
	}
}

func TestFullMemoryWritesUseTheVersionHeldByTheCaller(t *testing.T) {
	instance := serving(t, "9.9.9", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/api/memory/"+memoryID || r.Header.Get("If-Match") != `"2026-09-20T08:00:00.000000Z"` {
			t.Errorf("unexpected write: %s %v", r.URL, r.Header)
		}
		refusing(http.StatusPreconditionFailed, `{"type":"/problems/stale","title":"Changed","status":412}`)(w, r)
	})
	env := environment(t, map[string]string{config.EnvURL: instance.URL, config.EnvToken: secret})
	for i, args := range [][]string{
		{"memory", "edit", memoryID, "--file", "-", "--if-match", "2026-09-20T08:00:00Z"},
		{"memory", "rm", memoryID, "--if-match", `"2026-09-20T08:00:00.000000Z"`},
	} {
		got := runWith(t, strings.NewReader("{"+memoryInput+"}"), env, args...)
		if got.code != exit.Stale || len(instance.Requests) != i+1 || instance.Requests[i].Method != []string{"PUT", "DELETE"}[i] {
			t.Fatalf("wrong guarded operation: %#v, %d requests", got, len(instance.Requests))
		}
	}

	for _, args := range [][]string{{"memory", "edit", memoryID, "--file", "-"}, {"memory", "rm", memoryID}} {
		got := runWith(t, blocking{}, env, args...)
		if got.code != exit.Usage || len(instance.Requests) != 2 {
			t.Fatalf("write without reviewed version: %#v", got)
		}
	}
}

func TestMemorySizeBreakdownInStatsAndDashboard(t *testing.T) {
	instance := serving(t, "9.9.9", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		switch r.URL.Path {
		case "/api/dashboard":
			fmt.Fprintf(w, `{"tiles":[],"long_term_memory":%s}`, memoryStats)
		case "/api/memory/stats":
			fmt.Fprint(w, memoryStats)
		default:
			t.Errorf("unexpected stats request %s", r.URL)
		}
	})
	env := environment(t, map[string]string{config.EnvURL: instance.URL, config.EnvToken: secret})
	dashboard := run(t, env, "dashboard")
	stats := run(t, env, "memory", "stats")
	if stats.code != exit.OK || dashboard.code != exit.OK || dashboard.stdout != "# long term memory\n"+stats.stdout {
		t.Fatalf("inconsistent stats and dashboard: %#v, %#v", stats, dashboard)
	}
	for _, field := range []string{"allocated\t64.0 KiB", "active\tentries=1\tcontent=40 B", "trash\tentries=2\tcontent=81 B", memoryID + "\t40 B\tSicherung"} {
		if !strings.Contains(stats.stdout, field) {
			t.Errorf("missing %q: %s", field, stats.stdout)
		}
	}
}
