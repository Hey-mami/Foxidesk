// Package brand holds the product name for the Go server.
//
// The single source of truth is brand/brand.json at the repository root
// (CLAUDE.md). Go cannot embed files outside its module, so the name is
// repeated here and brand_test.go fails if the two ever differ.
package brand

// ProductName is brand.json "productName".
const ProductName = "FoxiDesk"
