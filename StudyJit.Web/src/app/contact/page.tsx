import type { Metadata } from "next";
import ContactForm from "./ContactForm";

export const metadata: Metadata = { title: "Contact" };

export default function ContactPage() {
  return (
    <div className="min-h-[calc(100vh-4rem)] flex flex-col items-center justify-center px-6">
      <div className="card p-8 max-w-lg w-full text-center">
        <h2 className="text-3xl font-bold text-gradient mb-4">
          Contact Us
        </h2>
        <p className="text-gray-700 dark:text-gray-300 mb-6">
          We&apos;d love to hear from you! Send your feedback, questions, or suggestions below.
        </p>

        <ContactForm />
      </div>
    </div>
  );
}
