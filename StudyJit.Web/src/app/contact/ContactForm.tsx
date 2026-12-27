"use client";

import { useState } from "react";

/**
 * The API has nowhere to send a message to yet, so this says it wasn't sent, and keeps what was typed, rather than
 * dropping it without a word.
 */
export default function ContactForm() {
  const [error, setError] = useState("");
  return (
    <form
      className="space-y-4"
      onSubmit={(e) => {
        e.preventDefault();
        setError("Messages can't be sent from here yet, so this one wasn't sent. Your text is still here to copy.");
      }}
    >
      <input type="text" placeholder="Your Name" aria-label="Your name" autoComplete="name" className="input" />
      <input type="email" placeholder="Your Email" aria-label="Your email" autoComplete="email" className="input" />
      <textarea placeholder="Your Message" aria-label="Your message" rows={5} required className="input resize-none" />
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <button type="submit" className="btn-primary w-full py-3">
        Send Message
      </button>
    </form>
  );
}
