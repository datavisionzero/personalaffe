package cmd

import (
	"fmt"
	"io"
	"os"

	"github.com/datavisionzero/personalaffe/src/cli/internal/config"
)

// readText reads a piece of a person's text from a file, or from stdin for `-`
// — never from an editor. An empty path means the flag was not given.
//
// It is here before the commands that need it because every one of them will:
// a scratchpad entry, a knowledge page, a task's description. What an agent
// pipes in is bytes, and the two things that must survive the trip are the ones
// that break first — text that is not ASCII, and text with newlines in it.
func readText(stdin io.Reader, path string) (*string, error) {
	if path == "" {
		return nil, nil
	}

	data, err := readContent(stdin, path)
	if err != nil {
		return nil, err
	}

	// Each application owns its text rules. Scratchpad drops one final newline
	// at the server; a Knowledge page keeps the whole Markdown document.
	text := string(data)
	return &text, nil
}

// readContent reads the supplied file or stdin exactly as it is.
func readContent(stdin io.Reader, path string) ([]byte, error) {
	var data []byte
	var err error

	if path == "-" {
		data, err = io.ReadAll(stdin)
	} else {
		data, err = os.ReadFile(path)
	}

	if err != nil {
		return nil, &config.UsageError{Message: fmt.Sprintf("cannot read %s: %v", path, err)}
	}

	return data, nil
}
