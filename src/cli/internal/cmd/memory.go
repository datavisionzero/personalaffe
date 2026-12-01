package cmd

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"strconv"
	"strings"
	"time"

	"github.com/spf13/cobra"

	"github.com/datavisionzero/personalaffe/src/cli/internal/api"
	"github.com/datavisionzero/personalaffe/src/cli/internal/client"
	"github.com/datavisionzero/personalaffe/src/cli/internal/config"
	"github.com/datavisionzero/personalaffe/src/cli/internal/render"
)

func newMemory(g *globals) *cobra.Command {
	memory := &cobra.Command{Use: "memory", Short: "Remember and recall durable knowledge in Long Term Memory."}
	memory.AddCommand(memorySearch(g), memoryShow(g), memoryAdd(g), memoryEdit(g), memoryRemove(g), memoryStats(g))
	return memory
}

func memorySearch(g *globals) *cobra.Command {
	var key, tag string
	var limit, offset int32
	search := &cobra.Command{
		Use: "search [WORDS...]", Short: "Search memory text, optionally filtered by exact topic key and tag.",
		RunE: func(cmd *cobra.Command, args []string) error {
			params := &api.SearchMemoriesParams{}
			if len(args) > 0 {
				query := strings.Join(args, " ")
				params.Q = &query
			}
			if key != "" {
				params.Key = &key
			}
			if tag != "" {
				params.Tag = &tag
			}
			if cmd.Flags().Changed("limit") {
				params.Limit = &limit
			}
			if cmd.Flags().Changed("offset") {
				params.Offset = &offset
			}
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			results, _, err := client.ReadJSON[api.MemoryResults](c.SearchMemories(cmd.Context(), params))
			if err != nil {
				return err
			}
			if g.json {
				return render.JSON(g.out(), results)
			}
			for _, row := range results.Items {
				fmt.Fprintf(g.out(), "%s\t%s\t%s\t%s\n", row.Id, oneLine(row.Key), oneLine(row.Title), oneLine(row.Snippet))
			}
			if results.HasMore {
				fmt.Fprintf(g.msg(), "pea: more entries; continue with --offset %d.\n", int64(offset)+int64(len(results.Items)))
			}
			return nil
		},
	}
	search.Flags().StringVar(&key, "key", "", "match a topic key exactly")
	search.Flags().StringVar(&tag, "tag", "", "match a tag exactly")
	search.Flags().Int32Var(&limit, "limit", 0, "entries per page (defaults to the instance's page size)")
	search.Flags().Int32Var(&offset, "offset", 0, "number of matches to skip")
	return search
}

func memoryShow(g *globals) *cobra.Command {
	return &cobra.Command{
		Use: "show ID", Short: "Print an entry's Markdown body, or its entire record with --json.", Args: cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			id, err := parseID(args[0])
			if err != nil {
				return err
			}
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			row, _, err := client.ReadJSON[api.MemoryRecord](c.ReadMemory(cmd.Context(), id))
			if err != nil {
				return err
			}
			if g.json {
				return render.JSON(g.out(), row)
			}
			_, err = io.WriteString(g.out(), row.Body)
			return err
		},
	}
}

func memoryAdd(g *globals) *cobra.Command {
	var file string
	add := &cobra.Command{
		Use: "add --file FILE|-", Short: "Create an entry or recover its ID when repeating an identical capture.", Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			draft, err := g.memoryDraft(file)
			if err != nil {
				return err
			}
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			row, _, err := client.ReadJSON[api.MemoryRecord](c.CreateMemory(cmd.Context(), draft))
			if err != nil {
				return err
			}
			return g.memorySaved(row)
		},
	}
	add.Flags().StringVar(&file, "file", "", "JSON record with key, title, body, tags and sources; - reads stdin")
	return add
}

func memoryEdit(g *globals) *cobra.Command {
	var file, version string
	edit := &cobra.Command{
		Use: "edit ID --file FILE|- --if-match VERSION", Short: "Replace an entry at its reviewed version.", Args: cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			id, err := parseID(args[0])
			if err != nil {
				return err
			}
			tag, err := memoryVersion(version)
			if err != nil {
				return err
			}
			draft, err := g.memoryDraft(file)
			if err != nil {
				return err
			}
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			row, _, err := client.ReadJSON[api.MemoryRecord](c.UpdateMemory(cmd.Context(), id, &api.UpdateMemoryParams{IfMatch: tag}, draft))
			if err != nil {
				return err
			}
			return g.memorySaved(row)
		},
	}
	edit.Flags().StringVar(&version, "if-match", "", "updated_at or ETag of the version read")
	edit.Flags().StringVar(&file, "file", "", "replacement JSON with key, title, body, tags and sources; - reads stdin")
	return edit
}

func memoryRemove(g *globals) *cobra.Command {
	var version string
	remove := &cobra.Command{
		Use: "rm ID --if-match VERSION", Short: "Move an entry to Trash at its reviewed version.", Args: cobra.ExactArgs(1),
		RunE: func(cmd *cobra.Command, args []string) error {
			id, err := parseID(args[0])
			if err != nil {
				return err
			}
			tag, err := memoryVersion(version)
			if err != nil {
				return err
			}
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			_, _, err = client.ReadJSON[struct{}](c.DeleteMemory(cmd.Context(), id, &api.DeleteMemoryParams{IfMatch: tag}))
			return err
		},
	}
	remove.Flags().StringVar(&version, "if-match", "", "updated_at or ETag of the version read")
	return remove
}

func (g *globals) memorySaved(row api.MemoryRecord) error {
	if g.json {
		return render.JSON(g.out(), row)
	}
	_, err := fmt.Fprintln(g.out(), row.Id)
	return err
}

func (g *globals) memoryDraft(file string) (api.MemoryDraft, error) {
	var draft api.MemoryDraft
	if file == "" {
		return draft, &config.UsageError{Message: "--file must name a JSON file or - for stdin"}
	}
	body, err := readContent(g.in(), file)
	if err != nil {
		return draft, err
	}
	// Reject misspelled field names before replacing a whole record.
	decoder := json.NewDecoder(bytes.NewReader(body))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&draft); err != nil {
		return draft, &config.UsageError{Message: fmt.Sprintf("invalid memory record: %v", err)}
	}
	if err := decoder.Decode(new(any)); err != io.EOF {
		return draft, &config.UsageError{Message: "expected one JSON record in --file"}
	}
	return draft, nil
}

func memoryVersion(version string) (string, error) {
	if version == "" {
		return "", &config.UsageError{Message: "--if-match requires the updated_at or ETag read from this entry"}
	}
	if updated, err := time.Parse(time.RFC3339Nano, version); err == nil {
		return client.EntityTag(updated), nil
	}
	return version, nil
}

func memoryStats(g *globals) *cobra.Command {
	return &cobra.Command{
		Use: "stats", Short: "Show allocated space, content sizes, and the largest active entries.", Args: cobra.NoArgs,
		RunE: func(cmd *cobra.Command, _ []string) error {
			_, c, err := g.asSomebody()
			if err != nil {
				return err
			}
			stats, _, err := client.ReadJSON[api.MemoryStats](c.ReadMemoryStats(cmd.Context()))
			if err != nil {
				return err
			}
			if g.json {
				return render.JSON(g.out(), stats)
			}
			writeMemoryStats(g.out(), stats)
			return nil
		},
	}
}

func writeMemoryStats(out io.Writer, stats api.MemoryStats) {
	fmt.Fprintf(out, "allocated\t%s\n", memoryBytes(stats.AllocatedBytes))
	fmt.Fprintf(out, "active\tentries=%d\tcontent=%s\n", stats.ActiveCount, memoryBytes(stats.ActiveContentBytes))
	fmt.Fprintf(out, "trash\tentries=%d\tcontent=%s\n", stats.TrashCount, memoryBytes(stats.TrashContentBytes))
	for _, entry := range stats.Largest {
		fmt.Fprintf(out, "largest\t%s\t%s\t%s\n", entry.Id, memoryBytes(entry.ContentBytes), oneLine(entry.Title))
	}
}

// JSON keeps the exact byte counts. Human output uses binary units for larger stores.
func memoryBytes(n int64) string {
	if n < 1024 {
		return strconv.FormatInt(n, 10) + " B"
	}
	size := float64(n) / 1024
	for _, unit := range []string{"KiB", "MiB", "GiB", "TiB", "PiB", "EiB"} {
		if size < 1024 {
			return fmt.Sprintf("%.1f %s", size, unit)
		}
		size /= 1024
	}
	return strconv.FormatInt(n, 10) + " B"
}
