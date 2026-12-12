import { describe, expect, it } from "vitest";
import { parseStatement } from "./Analysis";

describe("parseStatement", () => {
  it("reads debit and credit columns as signed amounts", () => {
    const lines = parseStatement(`Date,Reference,Description,Debit,Credit
05/01/2026,SI-100,"Invoice, January","10,000.00",
21/01/2026,EFT77,Payment received,,10000`);
    expect(lines).toEqual([
      { date: "2026-01-05", reference: "SI-100", description: "Invoice, January", amount: 10000 },
      { date: "2026-01-21", reference: "EFT77", description: "Payment received", amount: -10000 },
    ]);
  });

  it("reads a single amount column and skips blank or dateless rows", () => {
    const lines = parseStatement(`Date,Document,Amount
2026-02-01,CN-7,-500
Balance brought forward,,1200
`);
    expect(lines).toEqual([{ date: "2026-02-01", reference: "CN-7", description: null, amount: -500 }]);
  });
});
