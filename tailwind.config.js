/** @type {import('tailwindcss').Config} */
export default {
  darkMode: "class",
  content: ["./index.html", "./src/**/*.{ts,tsx}"],
  theme: {
    extend: {
      fontFamily: {
        sans: [
          "Segoe UI Variable Text",
          "Segoe UI",
          "Microsoft YaHei UI",
          "PingFang SC",
          "system-ui",
          "sans-serif",
        ],
        mono: [
          "Cascadia Code",
          "JetBrains Mono",
          "Consolas",
          "monospace",
        ],
      },
      colors: {
        brand: {
          50: "#ecfdf8",
          100: "#d1faee",
          200: "#a6f4de",
          300: "#6ce9c9",
          400: "#32d5b0",
          500: "#10b996",
          600: "#05967b",
          700: "#047864",
          800: "#065f51",
          900: "#064e43",
        },
      },
      boxShadow: {
        float: "0 14px 38px -8px rgba(15, 23, 42, 0.28), 0 4px 12px -2px rgba(15, 23, 42, 0.14)",
        "float-dark": "0 18px 44px -8px rgba(0, 0, 0, 0.65), 0 4px 14px -2px rgba(0, 0, 0, 0.45)",
      },
    },
  },
  plugins: [],
};
