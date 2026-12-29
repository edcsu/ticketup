"use client"

import { useId } from "react"
import { zodResolver } from "@hookform/resolvers/zod"
import { FormProvider, useController, useForm, useFormContext, type DefaultValues, type FieldValues, type UseFormReturn } from "react-hook-form"
import { Loader2Icon } from "lucide-react"
import type { z } from "zod"
import { ApiError } from "@/lib/api"
import { cn } from "@/lib/utils"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Textarea } from "@/components/ui/textarea"

export function useZodForm<T extends FieldValues>(schema: z.ZodType<T, T>, values: DefaultValues<T>) {
  return useForm<T>({ resolver: zodResolver(schema), defaultValues: values })
}

/** Sends the form, and puts the API's messages next to the right fields. */
export function Form<T extends FieldValues>({
  form,
  onSubmit,
  submit,
  children,
  className,
}: {
  form: UseFormReturn<T>
  onSubmit: (values: T) => Promise<unknown>
  submit: string
  children: React.ReactNode
  className?: string
}) {
  const { errors, isSubmitting } = form.formState
  const send = form.handleSubmit(async (values) => {
    try {
      await onSubmit(values)
    } catch (error) {
      const fields = error instanceof ApiError ? error.fields : {}
      const known = Object.entries(fields).filter(([name]) => name in values)
      known.forEach(([name, message]) => form.setError(name as never, { message }))
      if (known.length === 0) form.setError("root", { message: error instanceof ApiError ? error.message : "We couldn't reach TicketUp. Please try again." })
    }
  })
  return (
    <FormProvider {...form}>
      {/* "post" keeps passwords out of the address bar if someone submits before the page is ready. */}
      <form method="post" onSubmit={send} noValidate className={cn("grid gap-4", className)}>
        {children}
        {errors.root && (
          <p role="alert" className="text-sm text-destructive">
            {errors.root.message}
          </p>
        )}
        <Button type="submit" size="lg" disabled={isSubmitting}>
          {isSubmitting && <Loader2Icon className="animate-spin" />}
          {submit}
        </Button>
      </form>
    </FormProvider>
  )
}

type FieldProps = { name: string; label: string; hint?: string; className?: string }

function Shell({ id, name, label, hint, className, children }: FieldProps & { id: string; children: React.ReactNode }) {
  const { formState } = useFormContext()
  const message = formState.errors[name]?.message as string | undefined
  return (
    <div className={cn("grid content-start gap-1.5", className)}>
      <label htmlFor={id} className="text-sm font-medium">
        {label}
      </label>
      {children}
      {message ? (
        <p id={`${id}-note`} role="alert" className="text-xs text-destructive">
          {message}
        </p>
      ) : (
        hint && (
          <p id={`${id}-note`} className="text-xs text-muted-foreground">
            {hint}
          </p>
        )
      )}
    </div>
  )
}

export function TextField({ name, label, hint, className, ...input }: FieldProps & Omit<React.ComponentProps<typeof Input>, "name">) {
  const id = useId()
  const { register, formState } = useFormContext()
  return (
    <Shell {...{ id, name, label, hint, className }}>
      <Input id={id} aria-invalid={!!formState.errors[name]} aria-describedby={`${id}-note`} className="h-9" {...input} {...register(name)} />
    </Shell>
  )
}

export function AreaField({ name, label, hint, className, rows = 5 }: FieldProps & { rows?: number }) {
  const id = useId()
  const { register, formState } = useFormContext()
  return (
    <Shell {...{ id, name, label, hint, className }}>
      <Textarea id={id} rows={rows} aria-invalid={!!formState.errors[name]} aria-describedby={`${id}-note`} {...register(name)} />
    </Shell>
  )
}

export type Option = { value: string; label: string }

export function SelectField({ name, label, hint, className, options }: FieldProps & { options: Option[] }) {
  const id = useId()
  const { field } = useController({ name })
  return (
    <Shell {...{ id, name, label, hint, className }}>
      <Pick id={id} value={field.value} onChange={field.onChange} options={options} className="h-9! w-full" />
    </Shell>
  )
}

/** A dropdown on its own, for filters. */
export function Pick({
  value,
  onChange,
  options,
  className,
  ...trigger
}: { value: string; onChange: (value: string) => void; options: Option[]; className?: string } & Omit<React.ComponentProps<typeof SelectTrigger>, "value" | "onChange" | "className">) {
  return (
    <Select items={options} value={value} onValueChange={(next) => next !== null && onChange(next as string)}>
      <SelectTrigger className={className} {...trigger}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {options.map((o) => (
          <SelectItem key={o.value} value={o.value}>
            {o.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

export function CheckField({ name, label }: { name: string; label: string }) {
  const { field } = useController({ name })
  return (
    <label className="flex items-center gap-2 text-sm">
      <Checkbox checked={field.value} onCheckedChange={field.onChange} />
      {label}
    </label>
  )
}

/** Ticks for picking several things, such as events or ticket types. */
export function ChecksField({ name, label, hint, options }: FieldProps & { options: Option[] }) {
  const { field } = useController({ name })
  const chosen = field.value as string[]
  return (
    <Shell id={name} name={name} label={label} hint={hint}>
      <div id={name} role="group" aria-label={label} className="grid max-h-48 gap-2 overflow-y-auto rounded-lg border p-3">
        {options.map((o) => (
          <label key={o.value} className="flex items-center gap-2 text-sm">
            <Checkbox
              checked={chosen.includes(o.value)}
              onCheckedChange={(on) => field.onChange(on ? [...chosen, o.value] : chosen.filter((v) => v !== o.value))}
            />
            {o.label}
          </label>
        ))}
        {options.length === 0 && <p className="text-xs text-muted-foreground">Nothing to pick yet.</p>}
      </div>
    </Shell>
  )
}
