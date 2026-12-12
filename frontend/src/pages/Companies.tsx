import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useNavigate } from "react-router";
import { api } from "../api/client";
import type { Company, FiscalYear } from "../api/types";
import { useSession } from "../auth/session";
import { Table } from "../components/Table";
import { Button, Card, ErrorMessage, Field, Input, PageHeader, QueryState, Select } from "../components/ui";

export function Companies() {
  const navigate = useNavigate();
  const { signOut, session } = useSession();
  const companies = useQuery({ queryKey: ["companies"], queryFn: () => api.get<Company[]>("/api/v1/companies") });

  return (
    <div className="mx-auto max-w-4xl px-6 py-10">
      <PageHeader
        title="Companies"
        description="Choose the company whose books you want to work in."
        actions={
          <Button variant="ghost" onClick={signOut}>
            Sign out {session?.userId}
          </Button>
        }
      />
      <div className="space-y-6">
        <QueryState query={companies}>
          {(rows) => (
            <Table
              rows={rows}
              rowKey={(c) => c.id}
              onRowClick={(c) => navigate(`/c/${c.id}`)}
              empty="No companies yet. Create the first one below."
              columns={[
                { header: "Code", cell: (c) => <span className="font-medium">{c.code}</span> },
                { header: "Name", cell: (c) => c.name },
                { header: "KRA PIN", cell: (c) => c.taxPin },
                { header: "Currency", cell: (c) => c.baseCurrency },
              ]}
            />
          )}
        </QueryState>
        <CreateCompany onCreated={(id) => navigate(`/c/${id}`)} />
      </div>
    </div>
  );
}

function CreateCompany({ onCreated }: { onCreated: (id: string) => void }) {
  const queryClient = useQueryClient();
  const year = new Date().getFullYear();
  const [form, setForm] = useState({ code: "", name: "", taxPin: "", baseCurrency: "KES", template: "kenya-sme", fiscalStart: `${year}-01-01` });
  const set = (key: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [key]: e.target.value });

  const create = useMutation({
    mutationFn: async () => {
      const company = await api.post<Company>("/api/v1/companies", {
        code: form.code,
        name: form.name,
        baseCurrency: form.baseCurrency,
        taxPin: form.taxPin || null,
        template: form.template || null,
      });
      const start = new Date(`${form.fiscalStart}T00:00:00Z`);
      const end = new Date(Date.UTC(start.getUTCFullYear() + 1, start.getUTCMonth(), start.getUTCDate() - 1));
      await api.post<FiscalYear>(`/api/v1/companies/${company.id}/fiscal-years`, {
        name: `FY${end.getUTCFullYear()}`,
        startDate: form.fiscalStart,
        endDate: end.toISOString().slice(0, 10),
      });
      return company;
    },
    onSuccess: (company) => {
      void queryClient.invalidateQueries({ queryKey: ["companies"] });
      onCreated(company.id);
    },
  });

  return (
    <Card title="New company">
      <form
        className="grid grid-cols-1 gap-4 sm:grid-cols-3"
        onSubmit={(e) => {
          e.preventDefault();
          create.mutate();
        }}
      >
        <Field label="Code">{(id) => <Input id={id} value={form.code} onChange={set("code")} required maxLength={20} />}</Field>
        <Field label="Legal name" className="sm:col-span-2">
          {(id) => <Input id={id} value={form.name} onChange={set("name")} required />}
        </Field>
        <Field label="KRA PIN">{(id) => <Input id={id} value={form.taxPin} onChange={set("taxPin")} placeholder="P051234567A" />}</Field>
        <Field label="Base currency">{(id) => <Input id={id} value={form.baseCurrency} onChange={set("baseCurrency")} required maxLength={3} />}</Field>
        <Field label="Chart of accounts">
          {(id) => (
            <Select id={id} value={form.template} onChange={set("template")}>
              <option value="kenya-sme">Kenya SME (with VAT and withholding tax codes)</option>
              <option value="">Empty chart</option>
            </Select>
          )}
        </Field>
        <Field label="First fiscal year starts" hint="Twelve monthly periods are created.">
          {(id) => <Input id={id} type="date" value={form.fiscalStart} onChange={set("fiscalStart")} required />}
        </Field>
        <div className="flex items-end sm:col-span-2">
          <Button type="submit" busy={create.isPending}>
            Create company
          </Button>
        </div>
        <div className="sm:col-span-3">
          <ErrorMessage error={create.error} />
        </div>
      </form>
    </Card>
  );
}
