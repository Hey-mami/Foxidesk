package brand

import (
	"encoding/json"
	"errors"
	"os"
	"testing"
)

func TestProductNameMatchesBrandJSON(t *testing.T) {
	data, err := os.ReadFile("../../../brand/brand.json")
	if errors.Is(err, os.ErrNotExist) {
		t.Skip("brand.json not found (module built outside the repository)")
	}
	if err != nil {
		t.Fatal(err)
	}
	var b struct {
		ProductName string `json:"productName"`
	}
	if err := json.Unmarshal(data, &b); err != nil {
		t.Fatal(err)
	}
	if b.ProductName != ProductName {
		t.Fatalf("brand.json productName %q != brand.ProductName %q", b.ProductName, ProductName)
	}
}
