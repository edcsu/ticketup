// Amounts are whole numbers in the smallest unit. UGX and XOF have no cents, the others do.
export const currencies = ["UGX", "KES", "USD", "XOF"]
const decimals = (currency: string) => (["UGX", "XOF"].includes(currency) ? 0 : 2)

export function money(amount: number, currency: string) {
  const value = Math.abs(amount) / 10 ** decimals(currency)
  return `${amount < 0 ? "−" : ""}${currency} ${value.toLocaleString("en", { minimumFractionDigits: Number.isInteger(value) ? 0 : 2 })}`
}

export const price = (amount: number, currency: string) => (amount === 0 ? "Free" : money(amount, currency))
export const toMajor = (amount: number, currency: string) => amount / 10 ** decimals(currency)
export const toMinor = (value: number | string, currency: string) => Math.round(Number(value) * 10 ** decimals(currency))
