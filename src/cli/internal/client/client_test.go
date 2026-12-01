package client_test

import (
	"net/http"
	"testing"

	"github.com/datavisionzero/personalaffe/src/cli/internal/client"
)

func TestRedirectsStayOnTheInstanceOrigin(t *testing.T) {
	request := func(address string) *http.Request {
		t.Helper()
		req, err := http.NewRequest(http.MethodGet, address, nil)
		if err != nil {
			t.Fatal(err)
		}
		return req
	}
	redirect := client.Default().CheckRedirect
	via := []*http.Request{request("https://workspace.example/api")}
	for _, test := range []struct {
		address string
		allowed bool
	}{
		{"https://WORKSPACE.example:443/api/version", true},
		{"http://workspace.example/api", false},
		{"https://workspace.example:8443/api", false},
		{"https://other.workspace.example/api", false},
	} {
		err := redirect(request(test.address), via)
		if (err == nil) != test.allowed {
			t.Errorf("redirect to %s: %v", test.address, err)
		}
	}
}
